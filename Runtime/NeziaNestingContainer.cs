using System.Collections.Generic;
using Nezia.Native;
using UnityEngine;

namespace Nezia.Unity
{
    /// <summary>
    /// 子のサウンドを <b>子自身の設定のまま</b> 鳴らす Container の基底 (<see cref="NeziaSwitchContainer"/> /
    /// <see cref="NeziaSequenceContainer"/>)。
    ///
    /// <para>
    /// 音量・ピッチ・出力バス・3D・エフェクトなどは、子のアセットで設定する。この Container 自身の
    /// 音響設定は使わない (Inspector にも出さない)。子には、ほかの Container も指定できる。
    /// 子の登録を共有するので、同じ Clip をいくつの Container に入れても定義は増えない。
    /// </para>
    /// </summary>
    public abstract class NeziaNestingContainer : NeziaSoundAsset
    {
        // 子をたどっている途中か (Container が自分自身を含んでいても止まるように)。
        private bool _visiting;

        internal abstract int ChildCount { get; }

        /// <summary>子。未設定なら null。</summary>
        internal abstract NeziaSoundAsset ChildAt(int index);

        /// <summary>代表の子のサンプルレート (<see cref="NeziaAudioSource.time"/> の換算に使う)。</summary>
        public override int SampleRate
        {
            get
            {
                var r = Representative;
                return r != this ? r.SampleRate : 0;
            }
        }

        /// <summary>
        /// 音響設定の代表 (最初の子)。<see cref="NeziaAudioSource"/> が 3D の設定の一部だけを
        /// 上書きするとき、残りの値をここから取る。
        /// </summary>
        internal override NeziaSoundAsset Representative
        {
            get
            {
                if (_visiting) return this;
                _visiting = true;
                try
                {
                    for (int i = 0; i < ChildCount; i++)
                    {
                        var child = ChildAt(i);
                        if (child == null) continue;
                        var r = child.Representative;
                        if (r is not NeziaNestingContainer) return r;
                    }
                    return this;
                }
                finally { _visiting = false; }
            }
        }

        /// <summary>3D で鳴る子があるか。</summary>
        internal override bool IsSpatial
        {
            get
            {
                if (_visiting) return false;
                _visiting = true;
                try
                {
                    for (int i = 0; i < ChildCount; i++)
                    {
                        var child = ChildAt(i);
                        if (child != null && child.IsSpatial) return true;
                    }
                    return false;
                }
                finally { _visiting = false; }
            }
        }

        /// <summary>
        /// 子を読み込んでネイティブに登録する。通常は最初の再生で自動で行われる。
        /// 最初の再生での読み込みを避けたいときに、先に呼んでおく。
        /// </summary>
        public unsafe void Resolve() => TryGetSounds(NeziaEngine.RequireHandle(), out _, out _);

        /// <summary>
        /// 子の登録を取得する。失敗しても依存は張る (子を直したときに、この Container を登録し直すため)。
        /// </summary>
        private protected unsafe bool TryGetChild(
            Nezia.Native.NeziaEngine* engine, NeziaSoundAsset child, string label,
            out NeziaSoundId main, out NeziaSoundId raw)
        {
            main = raw = InvalidSoundId;
            if (child != null)
            {
                child.Dependents.Add(this);
                if (child.TryGetSounds(engine, out main, out raw)) return true;
            }
            Debug.LogWarning($"[Nezia] {name}: {label} のサウンドが未設定または無効なため、飛ばします。", this);
            return false;
        }

        /// <summary>登録できた分を <paramref name="owned"/> に足し、両方できたかを返す。</summary>
        private protected static bool Own(List<NeziaSoundId> owned, NeziaSoundId main, NeziaSoundId raw)
        {
            if (IsValidSound(main)) owned.Add(main);
            if (IsValidSound(raw)) owned.Add(raw);
            return IsValidSound(main) && IsValidSound(raw);
        }

        // Domain Reload 後はネイティブハンドルは無効。次の再生で登録し直させる。
        private protected void OnEnable() => ForgetRegistration();

        private protected void OnDisable()
        {
            InvalidateRegistration();
            NeziaNames.Remove(this);
        }
    }
}
