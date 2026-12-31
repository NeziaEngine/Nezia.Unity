using System.Collections.Generic;
using Nezia.Native;
using UnityEngine;

namespace Nezia.Unity
{
    /// <summary>
    /// 子 <see cref="NeziaSoundAsset"/> 群から擬似ランダムに 1 つ選んで再生するコンテナ。
    ///
    /// <para>
    /// Wwise の Random Container / FMOD の Multi Instrument 相当。Inspector で
    /// 子アセットを並べておけば、<see cref="NeziaAudioSource.sound"/> に直接ドロップして
    /// 単発クリップと同じインターフェースで鳴らせる（Phase 4-2 第一弾）。
    /// </para>
    ///
    /// <para>
    /// 子が <see cref="NeziaAudioClip"/> なら、この Container の設定 (音量・出力バス・3D など) で鳴らす。
    /// 子がほかの Container なら、その Container の設定のまま鳴らす。子は種類によらず同じ確率で選ぶ。
    /// </para>
    /// </summary>
    [CreateAssetMenu(menuName = "Nezia/Random Container", fileName = "NeziaRandomContainer")]
    public sealed class NeziaRandomContainer : NeziaSoundAsset
    {
        [SerializeField] internal NeziaSoundAsset[] children;

        /// <summary>子アセットの読み取り専用ビュー。</summary>
        public IReadOnlyList<NeziaSoundAsset> Children => children;

        // Container は子のいずれかに依存するため、長さは概念的に未確定。0 を返す。
        public override float Length => 0f;

        // 子をたどっている途中か (Container が自分自身を含んでいても止まるように)。
        private bool _visiting;

        // 代表的なサンプルレートとして最初の子のものを返す（time 計算の都合）。
        public override int SampleRate
        {
            get
            {
                if (children == null || _visiting) return 0;
                _visiting = true;
                try
                {
                    foreach (var child in children)
                    {
                        int rate = child != null ? child.SampleRate : 0;
                        if (rate > 0) return rate;
                    }
                    return 0;
                }
                finally { _visiting = false; }
            }
        }

        /// <summary>この Container か、子の Container が 3D で鳴るか。</summary>
        internal override bool IsSpatial
        {
            get
            {
                if (base.IsSpatial) return true;
                if (children == null || _visiting) return false;
                _visiting = true;
                try
                {
                    foreach (var child in children)
                        if (child != null && child is not NeziaAudioClip && child.IsSpatial) return true;
                    return false;
                }
                finally { _visiting = false; }
            }
        }

        /// <summary>
        /// 子をロードしてネイティブに登録する。多重呼び出しはキャッシュされる。
        /// 通常は <see cref="NeziaAudioSource.Play"/> 起動時に自動で呼ばれる。
        /// </summary>
        public unsafe void Resolve()
        {
            TryGetSounds(NeziaEngine.RequireHandle(), out _, out _);
        }

        internal override void CollectClips(HashSet<Object> seen, List<NeziaAudioClip> clips)
        {
            if (children == null || !seen.Add(this)) return;
            foreach (var child in children)
                if (child != null) child.CollectClips(seen, clips);
        }

        /// <summary>
        /// 子を 1 つランダムに選んで fire-and-forget で再生する（制御ハンドル不要なケース）。
        /// <paramref name="bus"/> が <c>default</c> または <see cref="NeziaBus.Invalid"/> の場合は
        /// このアセットの出力バス (未設定ならマスター) へ送る。
        /// </summary>
        public unsafe void PlayFireAndForget(
            float volume = 1f, float pitch = 1f, NeziaBus bus = default, bool looping = false)
        {
            var engine = NeziaEngine.RequireHandle();
            if (!TryGetSounds(engine, out var main, out _)) return;

            // ループと出力バスはこの再生だけのエミッターに上書きとして載せ、鳴らしたらすぐ破棄する
            // (ボイスは最後まで鳴る)。
            var emitter = LibNezia.nezia_emitter_create(engine);
            if (emitter.index == uint.MaxValue) return;
            var o = new NeziaEmitterOverride { mask = NeziaEmitterOverrides.Loop, looping = looping ? (byte)1 : (byte)0 };
            if (bus.IsValid)
            {
                o.mask |= NeziaEmitterOverrides.OutputBus;
                o.output_bus = bus.Id;
            }
            LibNezia.nezia_emitter_set_override(engine, emitter, &o);
            LibNezia.nezia_sound_play(engine, main, emitter, 0, volume, pitch);
            LibNezia.nezia_emitter_destroy(engine, emitter, 0);
        }

        // 子の Clip は、バッファごとにこのコンテナの既定値で登録する (互換モード用の素の Clip も)。
        // 子の Container は、それ自身の登録を使う。
        private protected override unsafe bool RegisterSounds(
            Nezia.Native.NeziaEngine* engine, List<NeziaSoundId> owned,
            out NeziaSoundId main, out NeziaSoundId raw)
        {
            main = raw = InvalidSoundId;
            if (children == null || children.Length == 0)
            {
                Debug.LogWarning($"[Nezia] {name}: NeziaRandomContainer has no children.", this);
                return false;
            }

            var effects = new List<NeziaClipEffect>();
            var sends = new List<NeziaClipSend>();
            var parameters = new List<NeziaClipGameParam>();
            var chain = AppendChain(engine, effects, sends, parameters); // 子の Clip は全員このコンテナの雛形を共有する
            var mains = new List<NeziaSoundId>(children.Length);
            var raws = new List<NeziaSoundId>(children.Length);
            var clips = new List<NeziaClipParams>(children.Length * 2);
            var slots = new List<int>(children.Length); // clips の 2 件ごとの、mains / raws での位置
            for (int i = 0; i < children.Length; i++)
            {
                var ch = children[i];
                if (ch == null) continue;
                if (ch is NeziaAudioClip clip)
                {
                    var buf = clip.GetOrLoadBuffer();
                    if (!buf.IsValid) continue;
                    clips.Add(MainClipParams(buf.Id, chain));
                    clips.Add(RawClipParams(buf.Id));
                    slots.Add(mains.Count);
                    mains.Add(InvalidSoundId);
                    raws.Add(InvalidSoundId);
                }
                else if (TryGetChild(engine, ch, $"{i} 番目の子", out var m, out var r))
                {
                    mains.Add(m);
                    raws.Add(r);
                }
            }
            if (mains.Count == 0)
            {
                Debug.LogWarning($"[Nezia] {name}: no valid children resolved.", this);
                return false;
            }

            if (clips.Count > 0)
            {
                var ids = RegisterClips(engine, clips.ToArray(), effects, sends, parameters);
                foreach (var id in ids)
                    if (IsValidSound(id)) owned.Add(id);
                for (int i = 0; i < slots.Count; i++)
                {
                    mains[slots[i]] = ids[i * 2];
                    raws[slots[i]] = ids[i * 2 + 1];
                    if (!IsValidSound(ids[i * 2]) || !IsValidSound(ids[i * 2 + 1])) return false;
                }
            }

            main = RegisterRandom(engine, mains.ToArray());
            if (IsValidSound(main)) owned.Add(main);
            raw = RegisterRandom(engine, raws.ToArray());
            if (IsValidSound(raw)) owned.Add(raw);
            return IsValidSound(main) && IsValidSound(raw);
        }

        private static unsafe NeziaSoundId RegisterRandom(
            Nezia.Native.NeziaEngine* engine, NeziaSoundId[] ids)
        {
            fixed (NeziaSoundId* p = ids)
            {
                return LibNezia.nezia_sound_register_random(engine, p, (nuint)ids.Length);
            }
        }

        // Domain Reload 後はネイティブハンドルは無効。次の再生で登録し直させる。
        private void OnEnable() => ForgetRegistration();

        private void OnDisable()
        {
            InvalidateRegistration();
            NeziaNames.Remove(this);
        }
    }
}
