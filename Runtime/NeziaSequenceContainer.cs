using System;
using System.Collections.Generic;
using Nezia.Native;
using UnityEngine;

namespace Nezia.Unity
{
    /// <summary><see cref="NeziaSequenceContainer"/> の鳴らし方。</summary>
    public enum NeziaSequenceMode
    {
        /// <summary>再生するたびに、次の子を 1 つ鳴らす (コンボ攻撃の声など)。</summary>
        Step = 0,
        /// <summary>1 回の再生で、子を順に続けて鳴らす (BGM のイントロ → ループなど)。</summary>
        Continuous = 1,
    }

    /// <summary>Continuous で、子と子をどうつなぐか (値は FFI の <c>NEZIA_SEQUENCE_JOIN_*</c> と同じ)。</summary>
    public enum NeziaSequenceJoin : byte
    {
        /// <summary>間に無音をはさむ。0 秒なら、すき間なくつなぐ。</summary>
        Gap = 0,
        /// <summary>前の子の終わりと次の子の始まりを重ねる。</summary>
        Crossfade = 1,
    }

    /// <summary>
    /// 子を並び順に鳴らす Container。
    ///
    /// <para>
    /// <see cref="NeziaSequenceMode.Continuous"/> のつなぎ目はサンプル単位で正確。ループする子は、そこで
    /// 鳴り続ける (BGM のイントロ → ループは、2 つ目の Clip の Loop をオンにして作る)。
    /// 1 回の再生でボイスを 2 つ使う。
    /// </para>
    ///
    /// <para>
    /// <see cref="NeziaAudioSource"/> の互換モード (Use Clip Defaults がオフ) では、子の Loop は使われず、
    /// Source の <c>loop</c> が並び全体のループになる。
    /// </para>
    /// </summary>
    [CreateAssetMenu(menuName = "Nezia/Sequence Container", fileName = "NeziaSequenceContainer")]
    public sealed class NeziaSequenceContainer : NeziaNestingContainer
    {
        [Header("Sequence")]
        [SerializeField,
         Tooltip("Step = 再生するたびに次の子を 1 つ鳴らす / Continuous = 1 回の再生で子を順に続けて鳴らす。")]
        private NeziaSequenceMode _mode = NeziaSequenceMode.Continuous;

        [SerializeField, Tooltip("上から順に鳴らすサウンド。Container も指定できる。")]
        private List<NeziaSoundAsset> _children = new();

        [SerializeField, Tooltip("Gap = 間に無音をはさむ (0 秒ですき間なし) / Crossfade = 前後の子を重ねる。")]
        private NeziaSequenceJoin _join = NeziaSequenceJoin.Gap;

        [SerializeField, Min(0f), Tooltip("無音または重ねる長さ (秒)。重ねるのは、各サウンドの長さの半分まで。")]
        private float _joinSeconds;

        /// <summary>鳴らし方。</summary>
        public NeziaSequenceMode Mode => _mode;

        /// <summary>子の読み取り専用ビュー。</summary>
        public IReadOnlyList<NeziaSoundAsset> Children => _children;

        /// <summary>子のつなぎ方 (Continuous のみ)。</summary>
        public NeziaSequenceJoin Join => _join;

        /// <summary>無音または重ねる長さ (秒、Continuous のみ)。</summary>
        public float JoinSeconds => _joinSeconds;

        /// <summary>
        /// <see cref="NeziaSequenceMode.Step"/> として内容を差し替える (実行時に組み立てる場合)。
        /// 鳴っている音には影響しない。
        /// </summary>
        public void SetStep(IEnumerable<NeziaSoundAsset> children)
            => Set(NeziaSequenceMode.Step, children, NeziaSequenceJoin.Gap, 0f, false);

        /// <summary>
        /// <see cref="NeziaSequenceMode.Continuous"/> として内容を差し替える (実行時に組み立てる場合)。
        /// <paramref name="loop"/> は並び全体のループ。鳴っている音には影響しない。
        /// </summary>
        public void SetContinuous(
            IEnumerable<NeziaSoundAsset> children, NeziaSequenceJoin join = NeziaSequenceJoin.Gap,
            float joinSeconds = 0f, bool loop = false)
            => Set(NeziaSequenceMode.Continuous, children, join, joinSeconds, loop);

        private void Set(
            NeziaSequenceMode mode, IEnumerable<NeziaSoundAsset> children, NeziaSequenceJoin join,
            float joinSeconds, bool loop)
        {
            if (children == null) throw new ArgumentNullException(nameof(children));
            _mode = mode;
            _children = new List<NeziaSoundAsset>(children);
            _join = join;
            _joinSeconds = Mathf.Max(0f, joinSeconds);
            SetLoop(loop);
            InvalidateRegistration();
        }

        internal override int ChildCount => _children?.Count ?? 0;
        internal override NeziaSoundAsset ChildAt(int index) => _children[index];

        private protected override unsafe bool RegisterSounds(
            Nezia.Native.NeziaEngine* engine, List<NeziaSoundId> owned,
            out NeziaSoundId main, out NeziaSoundId raw)
        {
            main = raw = InvalidSoundId;
            var mains = new List<NeziaSoundId>(ChildCount);
            var raws = new List<NeziaSoundId>(ChildCount);
            for (int i = 0; i < ChildCount; i++)
            {
                if (!TryGetChild(engine, _children[i], $"{i} 番目", out var m, out var r)) continue;
                mains.Add(m);
                raws.Add(r);
            }
            if (mains.Count == 0)
            {
                Debug.LogWarning($"[Nezia] {name}: 鳴らせる子がありません。", this);
                return false;
            }
            main = Register(engine, mains);
            raw = Register(engine, raws);
            if (Own(owned, main, raw)) return true;
            if (_mode == NeziaSequenceMode.Continuous)
                Debug.LogWarning(
                    $"[Nezia] {name}: Continuous の子は、入れ子の Sequence の中身も数えて 64 個までです。", this);
            return false;
        }

        private unsafe NeziaSoundId Register(Nezia.Native.NeziaEngine* engine, List<NeziaSoundId> ids)
        {
            fixed (NeziaSoundId* p = ids.ToArray())
            {
                if (_mode == NeziaSequenceMode.Step)
                    return LibNezia.nezia_sound_register_sequence_step(engine, p, (nuint)ids.Count);
                var o = new NeziaSequenceParams
                {
                    join = (byte)_join,
                    join_seconds = Mathf.Max(0f, _joinSeconds),
                    looping = Loop ? (byte)1 : (byte)0,
                };
                return LibNezia.nezia_sound_register_sequence_continuous(engine, p, (nuint)ids.Count, &o);
            }
        }
    }
}
