using System;
using Nezia.Native;
using UnityEngine;

namespace Nezia.Unity
{
    // ゲームパラメータの値の変更。
    public static partial class NeziaEngine
    {
        // NEZIA_NOTIFICATION_PARAM_VOICE_OVERFLOW
        private const byte NotificationParamVoiceOverflow = 16;

        /// <summary>
        /// <see cref="NeziaGameParameter"/> の値を変える。鳴っている音にもすぐ効く。毎フレーム呼んでよい。
        ///
        /// <para>
        /// <paramref name="gameObject"/> を渡すと、その GameObject で鳴らす音
        /// (<see cref="PostEvent(string, GameObject)"/> と <see cref="NeziaAudioSource"/>) だけの値になり、
        /// 全体の値より優先する。省略すると全体の値を変える。バスには全体の値だけが効く。
        /// </para>
        /// </summary>
        /// <returns>変えられたか。範囲の外の値は丸める。距離・向きから求める値と NaN は警告を出して <c>false</c>。</returns>
        public static unsafe bool SetParameter(
            NeziaGameParameter parameter, float value, GameObject gameObject = null)
        {
            if (parameter == null) throw new ArgumentNullException(nameof(parameter));
            var engine = RequireHandle();
            if (!parameter.CanSet(value)) return false;
            if (ReferenceEquals(gameObject, null)) return parameter.SetGlobal(engine, value);
            if (gameObject == null)
            {
                Debug.LogWarning("[Nezia] 破棄済みの GameObject で SetParameter が呼ばれました。");
                return false;
            }
            if (!gameObject.TryGetComponent(out NeziaGameObject owner))
                owner = gameObject.AddComponent<NeziaGameObject>();
            return owner.SetParameter(engine, parameter, value);
        }

        /// <summary>
        /// 名前 (<see cref="NeziaGameParameter.LogicalName"/>) で指定して値を変える。大文字小文字は区別しない。
        /// 使えるのは読み込み済みのアセットだけ (その値を使うサウンドや Mixer を読み込めば、一緒に読み込まれる)。
        /// </summary>
        public static bool SetParameter(string name, float value, GameObject gameObject = null)
            => NeziaGameParameter.TryFind(NeziaLogicalId.FromName(name), name, out var p)
               && SetParameter(p, value, gameObject);

        /// <summary>
        /// <see cref="SetParameter(string, float, GameObject)"/> と同じ。ハッシュを計算済みの名前で指定する。
        /// </summary>
        public static bool SetParameter(NeziaLogicalId id, float value, GameObject gameObject = null)
            => NeziaGameParameter.TryFind(id, null, out var p) && SetParameter(p, value, gameObject);

        /// <summary><paramref name="gameObject"/> の値を外し、全体の値に戻す。</summary>
        public static unsafe void ClearParameter(NeziaGameParameter parameter, GameObject gameObject)
        {
            if (parameter == null) throw new ArgumentNullException(nameof(parameter));
            if (gameObject == null || !gameObject.TryGetComponent(out NeziaGameObject owner)) return;
            owner.ClearParameter(RequireHandle(), parameter);
        }
    }
}
