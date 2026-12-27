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
    /// 子は <see cref="NeziaSoundAsset"/> 配列としており、現状は <see cref="NeziaAudioClip"/>
    /// のみ受理（非対応の子は <see cref="Resolve"/> で警告 + スキップ）。将来 core 側で
    /// <c>ContainerChild::Container</c> が公開されれば、Inspector 構造を変えずに
    /// ネスト Container にも対応できる。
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

        // 代表的なサンプルレートとして最初の子のものを返す（time 計算の都合）。
        public override int SampleRate
        {
            get
            {
                if (children == null) return 0;
                for (int i = 0; i < children.Length; i++)
                    if (children[i] != null && children[i].SampleRate > 0)
                        return children[i].SampleRate;
                return 0;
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

        // 子 (NeziaAudioClip) のバッファごとに、このコンテナの既定値で Clip を登録し、
        // それらを子に持つ Random Container を登録する (互換モード用の素の Clip でも同じく)。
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

            var buffers = new List<NeziaBufferId>(children.Length);
            for (int i = 0; i < children.Length; i++)
            {
                var ch = children[i];
                if (ch == null) continue;
                if (ch is NeziaAudioClip clip)
                {
                    var buf = clip.GetOrLoadBuffer();
                    if (buf.IsValid) buffers.Add(buf.Id);
                }
                else
                {
                    Debug.LogWarning(
                        $"[Nezia] {name}: child '{ch.name}' is {ch.GetType().Name}; " +
                        "nested containers are not supported yet, skipping.", this);
                }
            }
            if (buffers.Count == 0)
            {
                Debug.LogWarning($"[Nezia] {name}: no valid children resolved.", this);
                return false;
            }

            var effects = new List<NeziaClipEffect>();
            var sends = new List<NeziaClipSend>();
            var chain = AppendChain(effects, sends); // 子は全員このコンテナの雛形を共有する
            int n = buffers.Count;
            var clips = new NeziaClipParams[n * 2];
            for (int i = 0; i < n; i++)
            {
                clips[i] = MainClipParams(buffers[i], chain);
                clips[n + i] = RawClipParams(buffers[i]);
            }
            var ids = RegisterClips(engine, clips, effects, sends);
            foreach (var id in ids)
            {
                if (!IsValidSound(id)) return false;
                owned.Add(id);
            }

            main = RegisterRandom(engine, ids, 0, n);
            if (IsValidSound(main)) owned.Add(main);
            raw = RegisterRandom(engine, ids, n, n);
            if (IsValidSound(raw)) owned.Add(raw);
            return IsValidSound(main) && IsValidSound(raw);
        }

        private static unsafe NeziaSoundId RegisterRandom(
            Nezia.Native.NeziaEngine* engine, NeziaSoundId[] ids, int start, int count)
        {
            fixed (NeziaSoundId* p = &ids[start])
            {
                return LibNezia.nezia_sound_register_random(engine, p, (nuint)count);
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
