using System;
using UnityEngine;

namespace Nezia.Unity
{
    /// <summary>
    /// サウンドコーン (向きのある音)。GameObject の前方 (<c>transform.forward</c>) では普通に、
    /// 後ろへ回るほど小さく、こもって聞こえる。<see cref="NeziaSoundAsset.Cone"/> に設定する。
    /// </summary>
    [Serializable]
    public struct NeziaCone
    {
        [Tooltip("サウンドコーンを使う。3D (Spatial Blend が 0 より大きい) の音だけに効く。")]
        public bool enabled;

        [Range(0f, 360f), Tooltip("この角度の内側では満額で鳴る (度、前方を中心にした全体の角度)。")]
        public float innerAngle;

        [Range(0f, 360f), Tooltip("この角度の外側では Outer Volume / Outer Muffle がそのまま効く (度)。内角との間は滑らかにつながる。")]
        public float outerAngle;

        [Range(0f, 1f), Tooltip("外側での音量の倍率。")]
        public float outerVolume;

        [Range(0f, 1f), Tooltip("外側でのこもり。0 = なし、1 = 約 200 Hz まで落とす。0 より大きいと、ステレオの素材はモノラルで鳴る。")]
        public float outerMuffle;

        /// <summary>新しいアセットの既定値 (無効)。</summary>
        public static NeziaCone Default => new NeziaCone
        {
            enabled = false,
            innerAngle = 90f,
            outerAngle = 240f,
            outerVolume = 0.3f,
            outerMuffle = 0.3f,
        };
    }
}
