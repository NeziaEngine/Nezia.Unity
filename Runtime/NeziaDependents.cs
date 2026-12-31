using System;
using System.Collections.Generic;

namespace Nezia.Unity
{
    /// <summary>ネイティブに登録され、ほかのアセットの ID を参照するアセット (Event と Container)。</summary>
    internal interface INeziaRegisteredAsset
    {
        /// <summary>登録を解除する。次に使うときに登録し直す。</summary>
        void InvalidateRegistration();

        /// <summary>自分への弱参照。<see cref="NeziaDependents"/> 用に、1 アセットで 1 つを使い回す。</summary>
        WeakReference<INeziaRegisteredAsset> WeakSelf { get; }
    }

    /// <summary>
    /// あるアセットを参照している、登録済みのアセットの一覧。アセットを登録し直すとネイティブの ID が
    /// 変わるので、参照している側も登録し直させる。
    /// <para>
    /// 弱参照で持つ。強く参照すると、共有のアセット (Switch Group など) が残っているだけで、それを使った
    /// Container と、その中の音まで Unity が外せなくなる。
    /// </para>
    /// </summary>
    internal sealed class NeziaDependents
    {
        private const int FirstPrune = 16;

        private readonly HashSet<WeakReference<INeziaRegisteredAsset>> _assets = new();
        // この数に達したら、外れたアセットの分を取り除く。
        private int _pruneAt = FirstPrune;
        private bool _invalidating;

        internal int Count => _assets.Count;

        internal void Add(INeziaRegisteredAsset asset)
        {
            if (!_assets.Add(asset.WeakSelf) || _assets.Count < _pruneAt) return;
            _assets.RemoveWhere(static a => !TryGet(a, out _));
            _pruneAt = Math.Max(FirstPrune, _assets.Count * 2);
        }

        private static bool TryGet(WeakReference<INeziaRegisteredAsset> weak, out INeziaRegisteredAsset asset)
            => weak.TryGetTarget(out asset) && asset is UnityEngine.Object o && o != null;

        internal void InvalidateAll()
        {
            if (_invalidating || _assets.Count == 0) return;
            _invalidating = true;
            try
            {
                // 登録し直す中で、また載せることがある (Mixer のつなぎ) ので、先に空にする。
                var assets = new List<WeakReference<INeziaRegisteredAsset>>(_assets);
                _assets.Clear();
                foreach (var a in assets)
                    if (TryGet(a, out var asset)) asset.InvalidateRegistration();
            }
            finally { _invalidating = false; }
        }
    }
}
