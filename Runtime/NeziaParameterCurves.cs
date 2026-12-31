using System;
using Nezia.Native;
using UnityEngine;

namespace Nezia.Unity
{
    /// <summary>サウンドの <see cref="NeziaGameParameter"/> で動かすもの。カーブの縦軸の単位もこれで決まる。</summary>
    public enum NeziaParameterTarget : byte
    {
        /// <summary>音量 (dB、-96〜+24)。0 で変わらず、-96 以下は無音。元の音量に掛ける。</summary>
        [InspectorName("Volume (dB)")] Volume = 0,
        /// <summary>ピッチ (半音、±60)。0 で変わらない。元のピッチに掛ける。</summary>
        [InspectorName("Pitch (半音)")] Pitch = 1,
        /// <summary>こもりの量 (0〜1)。0 で変わらず、1 で約 200 Hz まで落とす。素材はモノラルにして鳴らす。</summary>
        [InspectorName("Low Pass (0〜1)")] LowPass = 2,
    }

    /// <summary>
    /// サウンドのつなぎ 1 件: どの値で、何を、どのカーブで動かすか。
    /// カーブの横軸は値そのもの (<see cref="NeziaGameParameter.MinValue"/>〜<see cref="NeziaGameParameter.MaxValue"/>)。
    /// </summary>
    [Serializable]
    public sealed class NeziaSoundParameter
    {
        [Tooltip("この音を動かす値。")]
        public NeziaGameParameter parameter;
        [Tooltip("動かすもの。Low Pass を使う音は、ステレオの素材もモノラルで鳴る。")]
        public NeziaParameterTarget target;
        [Tooltip("横軸はパラメータの値、縦軸は動かすものの値。")]
        public AnimationCurve curve = new();
    }

    /// <summary>バスの音量のつなぎ 1 件。カーブの縦軸は dB で、バスの Gain と Snapshot に掛ける。</summary>
    [Serializable]
    public sealed class NeziaBusParameter
    {
        public NeziaGameParameter parameter;
        public AnimationCurve curve = new();
    }

    /// <summary>
    /// バスのエフェクトのつなぎ 1 件。カーブの縦軸はエフェクトのパラメータの値そのもの (Hz、dB など)。
    /// つないでいる間は、エフェクトに設定した値と Snapshot より優先する。
    /// </summary>
    [Serializable]
    public sealed class NeziaEffectParameter
    {
        /// <summary>エフェクトのパラメータの番号 (<see cref="NeziaEffectKind"/> の説明を参照)。</summary>
        public byte effectParameter;
        public NeziaGameParameter parameter;
        public AnimationCurve curve = new();
    }

    internal static class NeziaParameterCurves
    {
        // NEZIA_GAME_PARAM_TARGET_* (csbindgen は定数を出力しない)。0〜2 は NeziaParameterTarget と同じ。
        internal const uint TargetVolume = 0;
        internal const uint TargetEffectParam = 3;

        // ネイティブの表と同じ点数。
        internal const int Samples = 64;

        /// <summary>カーブを、パラメータの範囲の端から端まで等間隔に読む。</summary>
        internal static void Sample(NeziaGameParameter parameter, AnimationCurve curve, Span<float> points)
        {
            for (int i = 0; i < points.Length; i++)
                points[i] = curve.Evaluate(
                    Mathf.Lerp(parameter.MinValue, parameter.MaxValue, i / (float)(points.Length - 1)));
        }

        /// <summary>
        /// カーブをネイティブに作る。未設定なら <c>false</c>。
        /// つないだ後は、つなぎが残っていても破棄してよい (使い終わってから解放される)。
        /// </summary>
        internal static unsafe bool TryCreate(
            Nezia.Native.NeziaEngine* engine, NeziaGameParameter parameter, uint target, AnimationCurve curve,
            out NeziaGameParamCurveId id)
        {
            id = default;
            if (curve == null || curve.length == 0) return false;
            float* points = stackalloc float[Samples];
            Sample(parameter, curve, new Span<float>(points, Samples));
            id = LibNezia.nezia_game_param_curve_create(engine, target, points, Samples);
            return id.index != uint.MaxValue;
        }
    }
}
