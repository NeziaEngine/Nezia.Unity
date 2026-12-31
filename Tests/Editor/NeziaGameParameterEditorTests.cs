using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Nezia.Unity.Editor.Tests
{
    /// <summary>ゲームパラメータの Inspector。</summary>
    public sealed class NeziaGameParameterEditorTests
    {
        private readonly List<Object> _objects = new();

        [TearDown]
        public void TearDown()
        {
            foreach (var o in _objects) Object.DestroyImmediate(o);
            _objects.Clear();
        }

        [Test]
        public void Drawer_FillsANeutralCurveOverTheParameterRange()
        {
            var parameter = Make<NeziaGameParameter>();
            parameter.Configure(1000f, 8000f, 1000f);
            var random = Make<NeziaRandomContainer>();
            var so = new SerializedObject(random);
            var list = so.FindProperty("_parameters");
            list.arraySize = 1;
            var element = list.GetArrayElementAtIndex(0);
            element.FindPropertyRelative("parameter").objectReferenceValue = parameter;
            element.FindPropertyRelative("curve").animationCurveValue = new AnimationCurve();
            so.ApplyModifiedProperties();

            var gui = new NeziaSoundParameterDrawer().CreatePropertyGUI(element);
            var curve = random.Parameters[0].curve;
            Assert.AreEqual(2, curve.length);
            Assert.AreEqual((1000f, 8000f), (curve[0].time, curve[1].time));
            Assert.AreEqual((0f, 0f), (curve[0].value, curve[1].value));
            var field = gui.Q<CurveField>();
            Assert.AreEqual(Rect.MinMaxRect(1000f, -96f, 8000f, 24f), field.ranges);
        }

        [Test]
        public void Inspector_ShowsOnlyWhatTheSourceUses()
        {
            var parameter = Make<NeziaGameParameter>();
            Assert.AreEqual((true, false), Shown(parameter));
            parameter.Configure(0f, 0f, 0f, source: NeziaGameParameterSource.Distance);
            Assert.AreEqual((false, true), Shown(parameter));
        }

        /// <summary>項目の並びはネイティブの番号なので、既定値がその番号の項目のものであること。</summary>
        [Test]
        public void EffectItems_FollowTheNativeOrder()
        {
            var reverb = new NeziaMixerAsset.Reverb { roomSize = 0f, damping = 1f, wet = 2f, dry = 3f, width = 4f };
            var comp = new NeziaMixerAsset.Compressor
            {
                thresholdDb = 0f, ratio = 1f, attackMs = 2f, releaseMs = 3f, kneeDb = 4f, makeupDb = 5f,
            };
            foreach (var e in new NeziaMixerAsset.BusEffect[]
                     {
                         new NeziaMixerAsset.LowPass { cutoff = 0f, q = 1f },
                         new NeziaMixerAsset.HighPass { cutoff = 0f, q = 1f }, reverb, comp,
                     })
            {
                var items = NeziaEffectParameterInfo.For(e.Kind);
                CollectionAssert.AreEqual(Enumerable.Range(0, items.Length).Select(i => (float)i), items.Select(i => i.Value(e)));
            }
        }

        [Test]
        public void MixerInspector_AddsAParameterToTheSelectedBus()
        {
            var mixer = Make<NeziaMixerAsset>();
            var node = new NeziaMixerAsset.BusNode { name = "BGM", parent = "", gain = 1f };
            node.effects.Add(new NeziaMixerAsset.LowPass { cutoff = 1234f });
            mixer.EditableBuses.Add(node);
            var parameter = Make<NeziaGameParameter>();
            var editor = UnityEditor.Editor.CreateEditor(mixer);
            _objects.Add(editor);
            var so = new SerializedObject(editor);
            so.FindProperty("_selectedBusIndex").intValue = 0;
            so.ApplyModifiedPropertiesWithoutUndo();

            var window = EditorWindow.CreateInstance<EditorWindow>();
            try
            {
                window.rootVisualElement.Add(editor.CreateInspectorGUI());
                window.Show();
                List<Button> Adds() => window.rootVisualElement.Query<Button>().ToList()
                    .Where(b => b.text == "+ Parameter").ToList();
                Assert.AreEqual(2, Adds().Count);
                Click(Adds()[0]); // Gain
                Click(Adds()[1]); // Low Pass
                Assert.AreEqual((1, 1), (node.parameters.Count, node.effects[0].parameters.Count));
                foreach (var f in Fields(window)) f.value = parameter;
                foreach (var f in Fields(window)) f.value = parameter;
                Assert.AreEqual(0f, node.parameters[0].curve.Evaluate(0.5f));
                Assert.AreEqual(1234f, node.effects[0].parameters[0].curve.Evaluate(0.5f));
            }
            finally { window.Close(); }
        }

        private static List<ObjectField> Fields(EditorWindow window)
            => window.rootVisualElement.Query<ObjectField>().ToList();

        private static void Click(Button button)
        {
            using var e = NavigationSubmitEvent.GetPooled();
            e.target = button;
            button.SendEvent(e);
        }

        private T Make<T>() where T : ScriptableObject
        {
            var o = ScriptableObject.CreateInstance<T>();
            _objects.Add(o);
            return o;
        }

        /// <summary>(動く速さの欄が出ているか、範囲の誤りの表示が出ているか)。</summary>
        private (bool speed, bool error) Shown(NeziaGameParameter parameter)
        {
            var editor = UnityEditor.Editor.CreateEditor(parameter);
            _objects.Add(editor);
            var root = editor.CreateInspectorGUI();
            bool Visible(VisualElement e) => e.style.display != DisplayStyle.None;
            return (Visible(root.Query<PropertyField>().Where(f => f.bindingPath == "_riseSeconds").First()),
                Visible(root.Query<HelpBox>().Where(h => h.messageType == HelpBoxMessageType.Error).First()));
        }
    }
}
