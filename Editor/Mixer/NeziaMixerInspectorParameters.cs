using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Nezia.Unity.Editor.Mixer
{
    // バスの音量とエフェクトを、ゲームパラメータにつなぐ欄。
    public sealed partial class NeziaMixerInspector
    {
        private VisualElement _busParametersRoot;

        private void BuildBusParametersSection(VisualElement parent)
        {
            _busParametersRoot = new VisualElement { style = { marginTop = 8f, flexShrink = 0f } };
            parent.Add(_busParametersRoot);
        }

        private void RefreshBusParameters()
        {
            if (_busParametersRoot == null) return;
            _busParametersRoot.Clear();
            var asset = Asset;
            if (asset == null || _selectedBusIndex < 0 || _selectedBusIndex >= asset.Buses.Count) return;
            var bus = asset.Buses[_selectedBusIndex];
            var list = bus.parameters ??= new List<NeziaBusParameter>();

            _busParametersRoot.Add(MakeParametersHeader("Gain Parameters", FontStyle.Bold, () =>
                list.Add(new NeziaBusParameter())));
            for (int i = 0; i < list.Count; i++)
            {
                var spec = list[i];
                _busParametersRoot.Add(MakeParameterRow(
                    null, spec.parameter, spec.curve, NeziaParameterCurveField.VolumeRange, "縦軸は dB。0 で変わらない。",
                    p =>
                    {
                        spec.parameter = p;
                        if (IsEmpty(spec.curve)) spec.curve = NeziaParameterCurveField.Flat(p, 0f);
                    },
                    c => spec.curve = c,
                    () => list.Remove(spec)));
            }
        }

        private void BuildEffectParameters(VisualElement row, NeziaMixerAsset.BusEffect effect)
        {
            var items = NeziaEffectParameterInfo.For(effect.Kind);
            if (items.Length == 0) return;
            var list = effect.parameters ??= new List<NeziaEffectParameter>();
            row.Add(MakeParametersHeader("Parameters", FontStyle.Normal, () =>
            {
                // まだつないでいない項目を選ぶ。
                int next = Enumerable.Range(0, items.Length)
                    .FirstOrDefault(k => list.All(p => p.effectParameter != k));
                list.Add(new NeziaEffectParameter { effectParameter = (byte)next });
            }));
            foreach (var spec in list)
            {
                var item = items[Mathf.Min(spec.effectParameter, items.Length - 1)];
                var labels = items.Select(x => x.Label).ToList();
                var popup = new DropdownField(labels, item.Label) { style = { width = 110f } };
                popup.RegisterValueChangedCallback(e => EditParameters(() =>
                {
                    spec.effectParameter = (byte)labels.IndexOf(e.newValue);
                    // 単位が変わるので、カーブを作り直す。
                    spec.curve = spec.parameter == null
                        ? new AnimationCurve()
                        : NeziaParameterCurveField.Flat(spec.parameter, items[spec.effectParameter].Value(effect));
                }));
                row.Add(MakeParameterRow(
                    popup, spec.parameter, spec.curve, (item.Min, item.Max),
                    $"縦軸は {item.Label} の値。つないでいる間は、上で設定した値の代わりに使う。",
                    p =>
                    {
                        spec.parameter = p;
                        if (IsEmpty(spec.curve)) spec.curve = NeziaParameterCurveField.Flat(p, item.Value(effect));
                    },
                    c => spec.curve = c,
                    () => list.Remove(spec)));
            }
        }

        private static bool IsEmpty(AnimationCurve curve) => curve == null || curve.length == 0;

        private VisualElement MakeParametersHeader(string title, FontStyle style, Action add)
        {
            var header = new VisualElement
            {
                style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, marginTop = 2f },
            };
            var label = new Label(title) { tooltip = "NeziaGameParameter で動かす。バスには全体の値だけが効く。" };
            label.style.unityFontStyleAndWeight = style;
            label.style.flexGrow = 1f;
            header.Add(label);
            header.Add(new Button(() => EditParameters(add)) { text = "+ Parameter" });
            return header;
        }

        private VisualElement MakeParameterRow(
            VisualElement lead, NeziaGameParameter parameter, AnimationCurve curve, (float, float) range, string tooltip,
            Action<NeziaGameParameter> setParameter, Action<AnimationCurve> setCurve, Action remove)
        {
            var row = new VisualElement
            {
                style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, marginTop = 2f },
            };
            if (lead != null) row.Add(lead);
            var asset = new ObjectField { objectType = typeof(NeziaGameParameter), allowSceneObjects = false, value = parameter };
            asset.style.flexGrow = 1f;
            asset.style.flexBasis = 0f;
            asset.RegisterValueChangedCallback(e =>
                EditParameters(() => setParameter(e.newValue as NeziaGameParameter)));
            row.Add(asset);

            var field = new CurveField { value = curve ?? new AnimationCurve(), tooltip = tooltip };
            field.style.flexGrow = 1f;
            field.style.flexBasis = 0f;
            field.SetEnabled(parameter != null);
            NeziaParameterCurveField.SetRanges(field, parameter, range);
            // カーブの編集中は欄を作り直さない (編集ウィンドウとのつながりが切れるため)。
            field.RegisterValueChangedCallback(e => EditParameters(() => setCurve(e.newValue), rebuild: false));
            row.Add(field);

            row.Add(new Button(() => EditParameters(remove)) { text = "×", style = { width = 24f } });
            return row;
        }

        private void EditParameters(Action edit, bool rebuild = true)
        {
            var asset = Asset;
            if (asset == null) return;
            Undo.RecordObject(asset, "Edit Mixer Parameters");
            edit();
            asset.InvalidateResolvedCache();
            EditorUtility.SetDirty(asset);
            if (!rebuild) return;
            RefreshBusParameters();
            RefreshEffectRows();
            UpdateValidationFooter();
        }
    }
}
