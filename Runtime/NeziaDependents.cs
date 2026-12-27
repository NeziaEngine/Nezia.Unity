using System.Collections.Generic;

namespace Nezia.Unity
{
    /// <summary>ネイティブに登録され、ほかのアセットの ID を参照するアセット (Event と Container)。</summary>
    internal interface INeziaRegisteredAsset
    {
        /// <summary>登録を解除する。次に使うときに登録し直す。</summary>
        void InvalidateRegistration();
    }

    /// <summary>
    /// あるアセットを参照している、登録済みのアセットの一覧。アセットを登録し直すとネイティブの ID が
    /// 変わるので、参照している側も登録し直させる。
    /// </summary>
    internal sealed class NeziaDependents
    {
        private readonly HashSet<INeziaRegisteredAsset> _assets = new();
        private bool _invalidating;

        internal void Add(INeziaRegisteredAsset asset) => _assets.Add(asset);

        internal void InvalidateAll()
        {
            if (_invalidating || _assets.Count == 0) return;
            _invalidating = true;
            try
            {
                foreach (var a in _assets)
                    if (a is UnityEngine.Object o && o != null) a.InvalidateRegistration();
            }
            finally
            {
                _assets.Clear();
                _invalidating = false;
            }
        }
    }
}
