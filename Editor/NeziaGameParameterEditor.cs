using System;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Nezia.Unity.Editor
{
    /// <summary><see cref="NeziaGameParameter"/> の Inspector。使わない項目を隠し、範囲の誤りを知らせる。</summary>
    [CustomEditor(typeof(NeziaGameParameter)), CanEditMultipleObjects]
    internal sealed class NeziaGameParameterEditor : UnityEditor.Editor
    {
        public override VisualElement CreateInspectorGUI()
        {
            var root = new VisualElement();
            InspectorElement.FillDefaultInspector(root, serializedObject, this);
            var badRange = new HelpBox("Max Value は Min Value より大きくしてください。", HelpBoxMessageType.Error);
            var auto = new HelpBox(
                "エンジンが音ごとに求める値です。SetParameter では書けません。" +
                "使えるのは 3D の音だけで、2D の音とバスでは Default Value になります。", HelpBoxMessageType.Info);
            root.Add(badRange);
            root.Add(auto);

            void Refresh()
            {
                bool game = serializedObject.FindProperty("_source").intValue == (int)NeziaGameParameterSource.Game;
                Show(badRange, serializedObject.FindProperty("_minValue").floatValue
                    >= serializedObject.FindProperty("_maxValue").floatValue);
                Show(auto, !game);
                root.Query<PropertyField>().ForEach(f =>
                {
                    if (f.bindingPath is "_riseSeconds" or "_fallSeconds") Show(f, game);
                });
            }
            Refresh();
            root.TrackSerializedObjectValue(serializedObject, _ => Refresh());
            return root;
        }

        private static void Show(VisualElement e, bool visible)
            => e.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
    }

    /// <summary>つなぎのカーブの編集欄。横軸はパラメータの範囲、縦軸は動かすものの範囲に合わせる。</summary>
    internal static class NeziaParameterCurveField
    {
        internal static (float min, float max) RangeOf(NeziaParameterTarget target) => target switch
        {
            NeziaParameterTarget.Pitch => (-60f, 60f),
            NeziaParameterTarget.LowPass => (0f, 1f),
            _ => VolumeRange,
        };

        internal static readonly (float min, float max) VolumeRange = (-96f, 24f);

        /// <summary>パラメータの範囲の端から端まで <paramref name="value"/> のままの線。</summary>
        internal static AnimationCurve Flat(NeziaGameParameter parameter, float value)
            => AnimationCurve.Constant(MinOf(parameter), MaxOf(parameter), value);

        internal static void SetRanges(CurveField field, NeziaGameParameter parameter, (float min, float max) y)
            => field.ranges = Rect.MinMaxRect(MinOf(parameter), y.min, MaxOf(parameter), y.max);

        private static float MinOf(NeziaGameParameter p) => p != null ? p.MinValue : 0f;

        private static float MaxOf(NeziaGameParameter p)
            => p == null ? 1f : p.MaxValue > p.MinValue ? p.MaxValue : p.MinValue + 1f;
    }

    /// <summary><see cref="NeziaSoundParameter"/> の描画。カーブが空なら「変わらない」線を入れる。</summary>
    [CustomPropertyDrawer(typeof(NeziaSoundParameter))]
    internal sealed class NeziaSoundParameterDrawer : PropertyDrawer
    {
        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var parameter = property.FindPropertyRelative(nameof(NeziaSoundParameter.parameter));
            var target = property.FindPropertyRelative(nameof(NeziaSoundParameter.target));
            var curve = property.FindPropertyRelative(nameof(NeziaSoundParameter.curve));

            var root = new VisualElement { style = { marginBottom = 4 } };
            root.Add(new PropertyField(parameter));
            root.Add(new PropertyField(target));
            var field = new CurveField("Curve") { tooltip = curve.tooltip };
            field.AddToClassList(BaseField<AnimationCurve>.alignedFieldUssClassName);
            root.Add(field);

            void Refresh()
            {
                var p = parameter.objectReferenceValue as NeziaGameParameter;
                NeziaParameterCurveField.SetRanges(
                    field, p, NeziaParameterCurveField.RangeOf((NeziaParameterTarget)target.intValue));
                if (p == null || curve.animationCurveValue.length > 0 || !property.editable) return;
                // 縦軸の 0 は、どれも「変わらない」。
                curve.animationCurveValue = NeziaParameterCurveField.Flat(p, 0f);
                curve.serializedObject.ApplyModifiedProperties();
            }
            Refresh();
            field.BindProperty(curve);
            root.TrackPropertyValue(parameter, _ => Refresh());
            root.TrackPropertyValue(target, _ => Refresh());
            // パラメータのアセットの範囲を変えた後でも、開くときに最新の範囲にする。
            field.RegisterCallback<PointerDownEvent>(_ => Refresh(), TrickleDown.TrickleDown);
            return root;
        }
    }

    /// <summary>バスのエフェクトの、動かせる項目。並びはネイティブのパラメータの番号。</summary>
    internal static class NeziaEffectParameterInfo
    {
        internal readonly struct Item
        {
            internal readonly string Label;
            internal readonly float Min, Max;
            internal readonly Func<NeziaMixerAsset.BusEffect, float> Value;

            internal Item(string label, float min, float max, Func<NeziaMixerAsset.BusEffect, float> value)
            {
                Label = label;
                Min = min;
                Max = max;
                Value = value;
            }
        }

        private static Item Of<T>(string label, float min, float max, Func<T, float> value)
            where T : NeziaMixerAsset.BusEffect => new(label, min, max, e => value((T)e));

        private static readonly Item[] s_lowPass =
        {
            Of<NeziaMixerAsset.LowPass>("Cutoff (Hz)", 20f, 20000f, e => e.cutoff),
            Of<NeziaMixerAsset.LowPass>("Q", 0.1f, 10f, e => e.q),
        };

        private static readonly Item[] s_highPass =
        {
            Of<NeziaMixerAsset.HighPass>("Cutoff (Hz)", 20f, 20000f, e => e.cutoff),
            Of<NeziaMixerAsset.HighPass>("Q", 0.1f, 10f, e => e.q),
        };

        private static readonly Item[] s_reverb =
        {
            Of<NeziaMixerAsset.Reverb>("Room Size", 0f, 1f, e => e.roomSize),
            Of<NeziaMixerAsset.Reverb>("Damping", 0f, 1f, e => e.damping),
            Of<NeziaMixerAsset.Reverb>("Wet", 0f, 1f, e => e.wet),
            Of<NeziaMixerAsset.Reverb>("Dry", 0f, 1f, e => e.dry),
            Of<NeziaMixerAsset.Reverb>("Width", 0f, 1f, e => e.width),
        };

        private static readonly Item[] s_compressor =
        {
            Of<NeziaMixerAsset.Compressor>("Threshold (dB)", -96f, 0f, e => e.thresholdDb),
            Of<NeziaMixerAsset.Compressor>("Ratio", 1f, 20f, e => e.ratio),
            Of<NeziaMixerAsset.Compressor>("Attack (ms)", 0f, 500f, e => e.attackMs),
            Of<NeziaMixerAsset.Compressor>("Release (ms)", 0f, 2000f, e => e.releaseMs),
            Of<NeziaMixerAsset.Compressor>("Knee (dB)", 0f, 24f, e => e.kneeDb),
            Of<NeziaMixerAsset.Compressor>("Makeup (dB)", -24f, 24f, e => e.makeupDb),
        };

        internal static Item[] For(NeziaEffectKind kind) => kind switch
        {
            NeziaEffectKind.LowPass => s_lowPass,
            NeziaEffectKind.HighPass => s_highPass,
            NeziaEffectKind.Reverb => s_reverb,
            NeziaEffectKind.Compressor => s_compressor,
            _ => Array.Empty<Item>(),
        };
    }
}
