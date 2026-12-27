using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine.UIElements;

namespace Nezia.Unity.Editor.Tests
{
    /// <summary>Switch / Sequence Container の Inspector に、効く項目だけが出ること。</summary>
    public sealed class NeziaContainerInspectorTests
    {
        [Test]
        public void Containers_ShowOnlyTheFieldsTheyUse()
        {
            CollectionAssert.AreEqual(
                new[] { "m_Script", "_logicalName", "_group", "_cases", "_defaultSound" },
                Fields<NeziaSwitchContainer>());
            CollectionAssert.AreEqual(
                new[] { "m_Script", "_logicalName", "_mode", "_children", "_join", "_joinSeconds", "_loop" },
                Fields<NeziaSequenceContainer>());
        }

        [Test]
        public void SwitchCase_ChoicesKeepAnUnknownValue()
        {
            var group = ScriptableObject.CreateInstance<NeziaSwitchGroup>();
            group.SetValues(new[] { "Grass", "", "Stone", "Grass" });
            CollectionAssert.AreEqual(new[] { "Grass", "Stone" }, NeziaSwitchCaseDrawer.Choices(group, "Stone"));
            CollectionAssert.AreEqual(new[] { "Old", "Grass", "Stone" }, NeziaSwitchCaseDrawer.Choices(group, "Old"));
            CollectionAssert.AreEqual(new[] { "" }, NeziaSwitchCaseDrawer.Choices(null, null));
            Object.DestroyImmediate(group);
        }

        [Test]
        public void SwitchCase_DrawerWritesTheChosenValue()
        {
            var group = ScriptableObject.CreateInstance<NeziaSwitchGroup>();
            group.SetValues(new[] { "Grass", "Stone" });
            var container = ScriptableObject.CreateInstance<NeziaSwitchContainer>();
            container.SetCases(group, new[] { new NeziaSwitchCase { value = "Grass" } });
            var window = EditorWindow.CreateInstance<EditorWindow>();
            try
            {
                var so = new SerializedObject(container);
                var gui = new NeziaSwitchCaseDrawer().CreatePropertyGUI(so.FindProperty("_cases").GetArrayElementAtIndex(0));
                window.rootVisualElement.Add(gui); // パネルに載っていないと変更のイベントが届かない
                window.Show();
                var popup = gui.Q<PopupField<string>>();
                Assert.AreEqual("Grass", popup.value);
                popup.value = "Stone";
                Assert.AreEqual("Stone", container.Cases[0].value);
            }
            finally
            {
                window.Close();
                Object.DestroyImmediate(container);
                Object.DestroyImmediate(group);
            }
        }

        private static List<string> Fields<T>() where T : NeziaSoundAsset
        {
            var asset = ScriptableObject.CreateInstance<T>();
            var editor = UnityEditor.Editor.CreateEditor(asset);
            try
            {
                return editor.CreateInspectorGUI().Q("default-inspector").Query<PropertyField>().ToList()
                    .Select(f => f.bindingPath).ToList();
            }
            finally
            {
                Object.DestroyImmediate(editor);
                Object.DestroyImmediate(asset);
            }
        }
    }
}
