using System;
using System.Collections.Generic;
using Nezia.Unity.Editor.Macros;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine.UIElements;

namespace Nezia.Unity.Editor
{
    /// <summary>
    /// <see cref="NeziaSoundAsset.SourceEffect"/> の描画。種類を選ぶと、その種類の項目が出る。
    /// ボイスに挿せない種類 (Reverb / Compressor) は選択肢に出さず、設定済みなら注意を出す。
    /// </summary>
    [CustomPropertyDrawer(typeof(NeziaSoundAsset.SourceEffect), true)]
    internal sealed class NeziaSourceEffectDrawer : PropertyDrawer
    {
        private const string None = "(種類を選ぶ)";

        private static readonly (string label, Type type)[] Kinds =
        {
            ("Low Pass", typeof(NeziaSoundAsset.LowPass)),
            ("High Pass", typeof(NeziaSoundAsset.HighPass)),
        };

        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            property = property.Copy();
            BreakSharedReference(property);
            var root = new VisualElement();
            var popup = new PopupField<string>("Effect");
            var fields = new VisualElement();
            root.Add(popup);
            root.Add(fields);

            string shown = null;
            void Rebuild()
            {
                shown = State(property);
                string current = Label(property);
                var choices = new List<string>();
                foreach (var k in Kinds) choices.Add(k.label);
                if (!choices.Contains(current)) choices.Insert(0, current);
                popup.choices = choices;
                popup.SetValueWithoutNotify(current);

                fields.Clear();
                if (property.managedReferenceValue is { } value && !IsVoiceEffect(value.GetType()))
                    fields.Add(new HelpBox(
                        $"{current} はボイスに挿せないので、鳴りません。Aux バスに挿して Send で送ってください。",
                        HelpBoxMessageType.Warning));
                var end = property.GetEndProperty();
                var p = property.Copy();
                for (bool enter = true; p.NextVisible(enter) && !SerializedProperty.EqualContents(p, end); enter = false)
                    // ボイスのエフェクトは Pre / Post のどちらでも同じ位置に入る。
                    if (p.name != nameof(NeziaSoundAsset.SourceEffect.position)) fields.Add(new PropertyField(p));
                fields.Bind(property.serializedObject);
                // マクロで作ったエフェクトの値は、Macros のつまみで変える。直接変えるには「展開」する。
                var memo = (property.managedReferenceValue as NeziaSoundAsset.SourceEffect)?.macro;
                popup.label = memo == null
                    ? "Effect"
                    : $"Effect ({NeziaMacroLibrary.Find(memo.name)?.Label ?? memo.name})";
                popup.SetEnabled(memo == null);
                fields.SetEnabled(memo == null);
            }

            popup.RegisterValueChangedCallback(e =>
            {
                var kind = Array.Find(Kinds, k => k.label == e.newValue);
                if (kind.type == null) return;
                property.managedReferenceValue = Activator.CreateInstance(kind.type);
                property.serializedObject.ApplyModifiedProperties();
                Rebuild();
            });
            Rebuild();
            // Macros で種類が変わったときや、展開したとき。
            root.TrackSerializedObjectValue(property.serializedObject, so =>
            {
                if (so.FindProperty(property.propertyPath) != null && State(property) != shown) Rebuild();
            });
            return root;
        }

        private static string State(SerializedProperty property)
            => $"{Label(property)}|{(property.managedReferenceValue as NeziaSoundAsset.SourceEffect)?.macro?.name}";

        private static bool IsVoiceEffect(Type t) => Array.Exists(Kinds, k => k.type == t);

        private static string Label(SerializedProperty property)
        {
            var type = property.managedReferenceValue?.GetType();
            if (type == null) return None;
            var kind = Array.Find(Kinds, k => k.type == type);
            return kind.label ?? type.Name;
        }

        /// <summary>
        /// リストの「+」は末尾の要素の参照を写すので、2 つの要素が同じエフェクトを指してしまう。
        /// 後ろのほうを空に戻す。
        /// </summary>
        private static void BreakSharedReference(SerializedProperty property)
        {
            const string marker = ".Array.data[";
            int at = property.propertyPath.LastIndexOf(marker, StringComparison.Ordinal);
            if (at < 0 || property.managedReferenceValue == null) return;
            var list = property.serializedObject.FindProperty(property.propertyPath.Substring(0, at));
            for (int i = 0; i < list.arraySize; i++)
            {
                var other = list.GetArrayElementAtIndex(i);
                if (other.propertyPath == property.propertyPath) return;
                if (other.managedReferenceId != property.managedReferenceId) continue;
                property.managedReferenceValue = null;
                property.serializedObject.ApplyModifiedProperties();
                return;
            }
        }
    }
}
