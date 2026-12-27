using System;
using UnityEngine;

namespace Nezia.Unity
{
    // Switch の値の変更。
    public static partial class NeziaEngine
    {
        /// <summary>
        /// <see cref="NeziaSwitchGroup"/> の値を変える。この後に呼んだ再生から効く (鳴っている音は変わらない)。
        ///
        /// <para>
        /// <paramref name="gameObject"/> を渡すと、その GameObject で鳴らす音 (<see cref="PostEvent(string, GameObject)"/>
        /// と <see cref="NeziaAudioSource"/>) だけの値になる。上書きは 1 つの GameObject につき 4 つの Group まで。
        /// 省略すると全体の値を変える。GameObject の値があれば、全体の値より優先する。
        /// </para>
        /// </summary>
        /// <returns>変えられたか。値の名前が無い・上書きが多すぎる場合は警告を出して <c>false</c>。</returns>
        public static unsafe bool SetSwitch(NeziaSwitchGroup group, string value, GameObject gameObject = null)
        {
            if (group == null) throw new ArgumentNullException(nameof(group));
            var engine = RequireHandle();
            if (!group.TryGetValue(value, out var index))
            {
                Debug.LogWarning($"[Nezia] SetSwitch: 値 '{value}' は {group.name} にありません。", group);
                return false;
            }
            if (ReferenceEquals(gameObject, null))
            {
                return group.SetGlobal(engine, value, index);
            }
            if (gameObject == null)
            {
                Debug.LogWarning("[Nezia] 破棄済みの GameObject で SetSwitch が呼ばれました。");
                return false;
            }
            if (!gameObject.TryGetComponent(out NeziaGameObject owner))
                owner = gameObject.AddComponent<NeziaGameObject>();
            return owner.SetSwitch(engine, group, value);
        }

        /// <summary><paramref name="gameObject"/> の上書きを外し、全体の値に戻す。</summary>
        public static unsafe void ClearSwitch(NeziaSwitchGroup group, GameObject gameObject)
        {
            if (group == null) throw new ArgumentNullException(nameof(group));
            if (gameObject == null || !gameObject.TryGetComponent(out NeziaGameObject owner)) return;
            owner.ClearSwitch(RequireHandle(), group);
        }
    }
}
