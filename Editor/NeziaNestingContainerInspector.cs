using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Nezia.Unity.Editor
{
    /// <summary>
    /// <see cref="NeziaNestingContainer"/> (Switch / Sequence) の Inspector の表示項目。
    /// 子の設定で鳴らすので、自分の音響設定は出さない。
    /// </summary>
    internal static class NeziaNestingContainerInspector
    {
        /// <summary>この項目を Inspector に出すか。</summary>
        internal static bool Shows(Object target, string property)
        {
            // 音声ファイルから import したアセットは読み取り専用。鳴り方と名前は import 設定で編集するので、
            // 変えられない同じ項目を二重に出さない。
            if (AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(target)) is NeziaAudioImporter)
                return !IsSoundAssetField(property);
            if (target is not NeziaNestingContainer) return true;
            if (property == "_logicalName") return true;
            if (property == "_loop") return target is NeziaSequenceContainer;
            return !IsSoundAssetField(property);
        }

        private static bool IsSoundAssetField(string property)
            => typeof(NeziaSoundAsset).GetField(
                property, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public) != null;

        /// <summary>Sequence: Continuous のときだけ使う項目を、モードに合わせて出し入れする。</summary>
        internal static void Bind(VisualElement container, SerializedObject so)
        {
            if (so.targetObject is not NeziaSequenceContainer) return;
            var fields = new List<PropertyField>();
            container.Query<PropertyField>().ForEach(f =>
            {
                if (f.bindingPath is "_loop" or "_join" or "_joinSeconds") fields.Add(f);
            });
            // ループは並びの設定なので、Sequence の項目の最後に置く。
            var loop = fields.Find(f => f.bindingPath == "_loop");
            if (loop != null)
            {
                loop.label = "Loop Sequence";
                loop.tooltip = "最後まで鳴らしたら先頭に戻る。1 つの子だけを繰り返すには、その子の Loop をオンにする。";
                container.Add(loop);
            }
            void Refresh(SerializedProperty mode)
            {
                bool continuous = mode.intValue == (int)NeziaSequenceMode.Continuous;
                foreach (var f in fields)
                    f.style.display = continuous ? DisplayStyle.Flex : DisplayStyle.None;
            }
            var modeProperty = so.FindProperty("_mode");
            Refresh(modeProperty);
            container.TrackPropertyValue(modeProperty, Refresh);
        }
    }

    /// <summary><see cref="NeziaSwitchCase"/> の描画。値は Switch Group の一覧から選ぶ。</summary>
    [CustomPropertyDrawer(typeof(NeziaSwitchCase))]
    internal sealed class NeziaSwitchCaseDrawer : PropertyDrawer
    {
        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var root = new VisualElement { style = { flexDirection = FlexDirection.Row } };
            var value = property.FindPropertyRelative(nameof(NeziaSwitchCase.value));
            var groupProperty = property.serializedObject.FindProperty("_group");
            var popup = new PopupField<string>
            {
                style = { width = Length.Percent(35), marginRight = 4 },
                formatListItemCallback = Label,
                formatSelectedValueCallback = Label,
            };

            string Label(string v)
            {
                if (string.IsNullOrEmpty(v)) return "(値を選ぶ)";
                var g = groupProperty?.objectReferenceValue as NeziaSwitchGroup;
                return g != null && g.TryGetValue(v, out _) ? v : $"{v} (一覧に無い値)";
            }
            void Refresh()
            {
                popup.choices = Choices(groupProperty?.objectReferenceValue as NeziaSwitchGroup, value.stringValue);
                popup.SetValueWithoutNotify(value.stringValue ?? string.Empty);
            }
            Refresh();
            popup.RegisterValueChangedCallback(e =>
            {
                value.stringValue = e.newValue;
                value.serializedObject.ApplyModifiedProperties();
            });
            // Group のアセットを編集した後でも、開くときに最新の一覧を出す。
            popup.RegisterCallback<PointerDownEvent>(_ => Refresh(), TrickleDown.TrickleDown);
            root.TrackPropertyValue(value, _ => Refresh());
            if (groupProperty != null) root.TrackPropertyValue(groupProperty, _ => Refresh());
            root.Add(popup);
            root.Add(new PropertyField(property.FindPropertyRelative(nameof(NeziaSwitchCase.sound)), string.Empty)
            {
                style = { flexGrow = 1 },
            });
            return root;
        }

        /// <summary>選べる値。今の値が一覧に無ければ、それも残す (勝手に別の値へ変えない)。</summary>
        internal static List<string> Choices(NeziaSwitchGroup group, string current)
        {
            var choices = new List<string>();
            if (group != null)
                foreach (var v in group.Values)
                    if (!string.IsNullOrEmpty(v) && !choices.Contains(v)) choices.Add(v);
            current ??= string.Empty;
            if (!choices.Contains(current)) choices.Insert(0, current);
            return choices;
        }
    }
}
