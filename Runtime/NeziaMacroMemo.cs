#if UNITY_EDITOR
using System;
using UnityEngine;

namespace Nezia.Unity
{
    /// <summary>
    /// (Editor 専用) エフェクトを意図マクロで作ったときの控え。Inspector のつまみを再び出すために持つ。
    ///
    /// <para>
    /// 1 つのマクロで作ったエフェクトは、どれも同じ控えを指す。鳴り方はエフェクトに入っている値だけで
    /// 決まるので、ビルドには入れない。
    /// </para>
    /// </summary>
    [Serializable]
    internal sealed class NeziaMacroMemo
    {
        /// <summary>種類 (nezia-cli の <c>macro list</c> の名前)。</summary>
        public string name;

        /// <summary>強さ (0〜1)。<see cref="linked"/> で、パラメータを選んだ後は使わない。</summary>
        public float amount = 0.5f;

        /// <summary>強さをゲームパラメータで動かすか (バスだけ)。</summary>
        public bool linked;

        public NeziaGameParameter parameter;

        /// <summary>横軸はパラメータの値、縦軸は強さ (0〜1)。</summary>
        public AnimationCurve curve = new();
    }
}
#endif
