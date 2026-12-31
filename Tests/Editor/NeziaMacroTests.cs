using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Nezia.Unity.Editor.Macros;
using Nezia.Unity.Editor.Mixer;
using Nezia.Unity.Editor.Preview;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using BusChain = Nezia.Unity.Editor.Macros.NeziaMacroChain<Nezia.Unity.NeziaMixerAsset.BusEffect>;
using SoundChain = Nezia.Unity.Editor.Macros.NeziaMacroChain<Nezia.Unity.NeziaSoundAsset.SourceEffect>;

namespace Nezia.Unity.Editor.Tests
{
    /// <summary>意図マクロ。レシピは同梱の nezia-cli / nezia-daemon から取る。</summary>
    public sealed class NeziaMacroTests
    {
        private const string Dir = "Assets/NeziaMacroTests";
        private readonly List<Object> _objects = new();

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            AssetDatabase.CreateFolder("Assets", "NeziaMacroTests");
            bool done = NeziaMacroLibrary.All != null;
            NeziaMacroLibrary.Load(() => done = true, retry: true);
            for (double end = EditorApplication.timeSinceStartup + 20; !done && EditorApplication.timeSinceStartup < end;)
                yield return null;
            Assert.IsNotNull(NeziaMacroLibrary.All, NeziaMacroLibrary.Error);
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var o in _objects) if (o != null) Object.DestroyImmediate(o);
            _objects.Clear();
            AssetDatabase.DeleteAsset(Dir);
        }

        private static NeziaMacro Macro(string name) => NeziaMacroLibrary.Find(name);

        /// <summary>つまみで読む表が、nezia-cli で強さを渡したときと同じ値になる。</summary>
        [Test]
        public void Tables_MatchTheCli([Values(0f, 0.29f, 0.7f, 1f)] float amount)
        {
            Assert.GreaterOrEqual(NeziaMacroLibrary.All.Count, 3);
            foreach (var macro in NeziaMacroLibrary.All)
            {
                var r = NeziaCliClient.Run($"macro resolve {macro.Name} {amount:0.00}");
                Assert.IsTrue(r.ok, r.ErrorText);
                Assert.AreEqual(r.effects.Length, macro.Effects.Length);
                for (int i = 0; i < r.effects.Length; i++)
                {
                    var (kind, values) = r.effects[i].Read();
                    Assert.AreEqual(kind, macro.Effects[i].Kind);
                    Assert.AreEqual(NeziaEffectPosition.Pre, macro.Effects[i].Position);
                    var names = NeziaMacro.FieldNames(kind);
                    Assert.AreEqual(NeziaEffectParameterInfo.For(kind).Length, names.Length);
                    for (int k = 0; k < names.Length; k++)
                    {
                        float expected = (float)values.GetType().GetField(names[k]).GetValue(values);
                        Assert.That(macro.Effects[i].Value(k, amount), Is.EqualTo(expected).Within(0.01).Percent,
                            $"{macro.Name} {kind}.{names[k]}");
                    }
                }
            }
        }

        /// <summary>
        /// 日本語が、受け取る側でも渡す側でも化けない。Unity Hub から起動した Editor には LANG が無く、
        /// 端末から起動したときと既定の文字コードが違うので、LANG を外して流すと確実に検出できる。
        /// </summary>
        [Test]
        public void Japanese_SurvivesTheCli()
        {
            Assert.AreEqual("こもり", Macro("muffle").Label);
            var r = NeziaCliClient.Run("macro resolve \"電話越し\"");
            Assert.IsFalse(r.ok);
            StringAssert.Contains("電話越し", r.error.msg);
        }

        /// <summary>FieldNames の並びが、つなぎで使う項目の番号と同じ。</summary>
        [Test]
        public void FieldNames_FollowTheNativeNumbers()
        {
            foreach (var e in new NeziaMixerAsset.BusEffect[]
                     {
                         new NeziaMixerAsset.LowPass(), new NeziaMixerAsset.HighPass(),
                         new NeziaMixerAsset.Reverb(), new NeziaMixerAsset.Compressor(),
                     })
            {
                var names = NeziaMacro.FieldNames(e.Kind);
                for (int k = 0; k < names.Length; k++) e.GetType().GetField(names[k]).SetValue(e, 100f + k);
                CollectionAssert.AreEqual(Enumerable.Range(0, names.Length).Select(k => 100f + k),
                    NeziaEffectParameterInfo.For(e.Kind).Select(i => i.Value(e)));
            }
        }

        [Test]
        public void Expanding_KeepsWhatIsPlayed([Values("muffle", "telephone", "distance")] string name, [Values] bool linked)
        {
            var (mixer, bus) = Mixer();
            var memo = BusChain.Add(bus.effects, Macro(name));
            if (linked)
            {
                memo.linked = true;
                memo.parameter = Parameter("health", 0f, 100f, 100f);
                memo.curve = AnimationCurve.Linear(0f, 1f, 100f, 0f);
                BusChain.Write(bus.effects, memo, Macro(name));
            }
            var before = NeziaPreviewJson.BuildMixerJson(mixer);
            Assert.AreEqual(linked, before.Contains("\"health\""));
            BusChain.Expand(bus.effects, memo);
            Assert.IsEmpty(BusChain.Memos(bus.effects));
            Assert.AreEqual(before, NeziaPreviewJson.BuildMixerJson(mixer));
        }

        /// <summary>つないだカーブを、エンジンが読む位置で読むと、強さをその場で計算した値になる。</summary>
        [Test]
        public void LinkedCurve_FollowsTheAmount()
        {
            var (_, bus) = Mixer();
            var health = Parameter("health", 0f, 100f, 80f);
            var memo = new NeziaMacroMemo
            {
                linked = true, parameter = health,
                // 0 のとき最も強く、70 以上で元の音。
                curve = new AnimationCurve(new Keyframe(0f, 1f, 0f, -0.5f / 30f), new Keyframe(30f, 0.5f, -0.5f / 30f, -0.5f / 40f),
                    new Keyframe(70f, 0f, -0.5f / 40f, 0f), new Keyframe(100f, 0f)),
            };
            foreach (var macro in NeziaMacroLibrary.All)
            {
                bus.effects.Clear();
                BusChain.Write(bus.effects, memo, macro);
                BusChain.Write(bus.effects, memo, macro); // 書き直しても増えない
                Assert.AreEqual(macro.Effects.Length, bus.effects.Count);
                for (int i = 0; i < macro.Effects.Length; i++)
                {
                    var recipe = macro.Effects[i];
                    var links = bus.effects[i].parameters;
                    CollectionAssert.AreEqual(
                        Enumerable.Range(0, recipe.Tables.Length).Where(recipe.Moves), links.Select(l => (int)l.effectParameter));
                    foreach (var link in links)
                    {
                        var points = new float[NeziaParameterCurves.Samples];
                        NeziaParameterCurves.Sample(health, link.curve, points);
                        for (int n = 0; n < points.Length; n++)
                        {
                            float expected = recipe.Value(link.effectParameter, memo.curve.Evaluate(100f * n / 63f));
                            Assert.That(points[n], Is.EqualTo(expected).Within(0.006f * expected + 1e-4f), $"{macro.Name} {n}");
                        }
                        Assert.Less(link.curve.length, 40, "点を省けていない");
                    }
                }
            }
            Assert.AreEqual(20000f, ((NeziaMixerAsset.LowPass)bus.effects[0]).cutoff, 1f, "既定値 80 での値");
        }

        /// <summary>種類を変えても同じ場所に入り、ほかのエフェクトと sidechain の送り先は変わらない。</summary>
        [Test]
        public void ChangingTheKind_StaysInPlace()
        {
            var (_, bus) = Mixer();
            bus.effects.Add(new NeziaMixerAsset.LowPass { cutoff = 111f });
            var memo = BusChain.Add(bus.effects, Macro("muffle"));
            bus.effects.Add(new NeziaMixerAsset.Compressor());
            BusChain.Write(bus.effects, memo, Macro("telephone"));
            CollectionAssert.AreEqual(
                new[] { NeziaEffectKind.LowPass, NeziaEffectKind.HighPass, NeziaEffectKind.LowPass, NeziaEffectKind.Compressor },
                bus.effects.Select(e => e.Kind));
            Assert.AreEqual(111f, ((NeziaMixerAsset.LowPass)bus.effects[0]).cutoff);
            BusChain.Remove(bus.effects, memo);
            Assert.AreEqual(2, bus.effects.Count);
        }

        /// <summary>保存して読み直しても、同じマクロのエフェクトは同じ控えを指す。</summary>
        [Test]
        public void Memo_SurvivesSaving_AndStaysOutOfBuilds()
        {
            var (mixer, bus) = Mixer();
            _objects.Remove(mixer);
            BusChain.Add(bus.effects, Macro("telephone")).amount = 0.7f;
            BusChain.Add(bus.effects, Macro("telephone"));
            AssetDatabase.CreateAsset(mixer, Dir + "/Mixer.asset");
            AssetDatabase.SaveAssets();
            Resources.UnloadAsset(mixer);
            mixer = AssetDatabase.LoadAssetAtPath<NeziaMixerAsset>(Dir + "/Mixer.asset");
            var effects = mixer.EditableBuses[0].effects;
            Assert.AreEqual(4, effects.Count);
            CollectionAssert.AreEqual(new[] { 0.7f, 0.5f }, BusChain.Memos(effects).Select(m => m.amount));
            Assert.AreSame(effects[0].macro, effects[1].macro);

            const string output = "Temp/NeziaMacroTests";
            Directory.CreateDirectory(output);
            var build = new AssetBundleBuild { assetBundleName = "macro", assetNames = new[] { Dir + "/Mixer.asset" } };
            Assert.IsNotNull(BuildPipeline.BuildAssetBundles(output, new[] { build },
                BuildAssetBundleOptions.UncompressedAssetBundle | BuildAssetBundleOptions.ForceRebuildAssetBundle,
                EditorUserBuildSettings.activeBuildTarget));
            var bytes = Encoding.GetEncoding("ISO-8859-1").GetString(File.ReadAllBytes(output + "/macro"));
            StringAssert.Contains("BGM", bytes);
            StringAssert.Contains("HighPass", bytes);
            StringAssert.DoesNotContain("telephone", bytes);
            StringAssert.DoesNotContain("NeziaMacroMemo", bytes);
        }

        [Test]
        public void MixerInspector_EditsTheMacro()
        {
            var (mixer, bus) = Mixer();
            bus.effects.Add(new NeziaMixerAsset.LowPass());
            bus.effects.Add(new NeziaMixerAsset.Compressor());
            mixer.EditableSends.Add(new NeziaMixerAsset.SendNode
            {
                source = "SE", targetBus = "BGM", target = NeziaMixerAsset.SendTargetKind.CompressorSidechain, targetEffectIndex = 1,
            });
            var editor = Editor(mixer);
            var so = new SerializedObject(editor);
            so.FindProperty("_selectedBusIndex").intValue = 0;
            so.ApplyModifiedPropertiesWithoutUndo();
            WithWindow(editor.CreateInspectorGUI(), root =>
            {
                var section = root.Q<NeziaMacroSection<NeziaMixerAsset.BusEffect>>();
                CollectionAssert.AreEqual(NeziaMacroLibrary.All, section.Choices);
                section.AddMacro(Macro("muffle"));
                Assert.AreEqual(3, bus.effects.Count);
                var lpf = (NeziaMixerAsset.LowPass)bus.effects[2];
                float half = lpf.cutoff;
                Undo.IncrementCurrentGroup();
                section.Q<Slider>().value = 1f;
                Assert.AreEqual(200f, lpf.cutoff, 0.1f);

                // 元に戻した後も、同じマクロを編集できる (増えない)。
                Undo.PerformUndo();
                bus = mixer.EditableBuses[0];
                Assert.AreEqual(half, ((NeziaMixerAsset.LowPass)bus.effects[2]).cutoff, 0.1f);
                Assert.AreEqual(0.5f, section.Q<Slider>().value);
                section.Q<Slider>().value = 1f;
                Assert.AreEqual(3, bus.effects.Count);
                Assert.AreEqual(200f, ((NeziaMixerAsset.LowPass)bus.effects[2]).cutoff, 0.1f);

                // マクロのエフェクトは、展開するまで直接編集できない。
                bool Editable() => root.Query<Slider>().ToList().Last(s => s.label == "Cutoff").enabledInHierarchy;
                Assert.IsFalse(Editable());
                Click(section, "展開");
                Assert.IsTrue(Editable());
                Assert.AreEqual(200f, ((NeziaMixerAsset.LowPass)bus.effects[2]).cutoff, 0.1f);

                // 数値を直接変えたことが、Play Mode の音に反映される。
                var edited = typeof(NeziaMixerAsset).GetField("_edited",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                edited.SetValue(mixer, false);
                root.Query<Slider>().ToList().Last(s => s.label == "Cutoff").value = 300f;
                Assert.IsTrue((bool)edited.GetValue(mixer));

                // 手前のエフェクトを消しても、sidechain は同じ Compressor を指す。
                var removes = root.Query<Button>().ToList().Where(b => b.text == "×").ToList();
                Click(removes[0]);
                Assert.AreEqual(2, bus.effects.Count);
                Assert.IsInstanceOf<NeziaMixerAsset.Compressor>(bus.effects[mixer.Sends[0].targetEffectIndex]);
            });
        }

        [Test]
        public void SoundInspector_OffersOnlyVoiceMacros()
        {
            var sound = Make<NeziaRandomContainer>();
            var editor = Editor(sound);
            WithWindow(editor.CreateInspectorGUI(), root =>
            {
                var section = root.Q<NeziaMacroSection<NeziaSoundAsset.SourceEffect>>();
                CollectionAssert.AreEquivalent(new[] { "muffle", "telephone" }, section.Choices.Select(m => m.Name));
                section.AddMacro(Macro("telephone"));
                section.Q<Slider>().value = 0.7f;
                Assert.AreEqual(176.83f, ((NeziaSoundAsset.HighPass)sound.Effects[0]).cutoff, 0.1f);
                Assert.AreEqual(5300.2f, ((NeziaSoundAsset.LowPass)sound.Effects[1]).cutoff, 1f);
                var before = NeziaPreviewJson.BuildClipJson(sound);
                StringAssert.Contains("\"highPass\"", before);
                Click(section, "展開");
                Assert.AreEqual(before, NeziaPreviewJson.BuildClipJson(sound));
                Assert.IsNull(section.Q<Slider>());
            });
        }

        /// <summary>一覧を読み終わる前に Inspector を閉じても、例外にならず、次に開いた方が使える。</summary>
        [UnityTest]
        public IEnumerator ClosingBeforeTheListArrives_IsSafe()
        {
            NeziaMacroLibrary.Set(null);
            var closed = Editor(Make<NeziaRandomContainer>());
            WithWindow(closed.CreateInspectorGUI(), _ => { });
            Object.DestroyImmediate(closed);
            var window = EditorWindow.CreateInstance<EditorWindow>();
            try
            {
                window.rootVisualElement.Add(Editor(Make<NeziaRandomContainer>()).CreateInspectorGUI());
                window.Show();
                Button Add() => window.rootVisualElement.Query<Button>().ToList().Single(b => b.text == "+ Macro");
                Assert.IsFalse(Add().enabledSelf);
                for (double end = EditorApplication.timeSinceStartup + 20;
                     NeziaMacroLibrary.All == null && EditorApplication.timeSinceStartup < end;)
                    yield return null;
                Assert.IsTrue(Add().enabledSelf);
                LogAssert.NoUnexpectedReceived();
            }
            finally { window.Close(); }
        }

        /// <summary>音声ファイルでは import の設定を編集し、Apply でクリップに反映される。</summary>
        [Test]
        public void Importer_AppliesTheMacro()
        {
            const string wav = Dir + "/beep.wav";
            File.WriteAllBytes(wav, NeziaAudioImporterTests.SilentWav());
            AssetDatabase.ImportAsset(wav, ImportAssetOptions.ForceSynchronousImport);
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            var importer = (NeziaAudioImporter)AssetImporter.GetAtPath(wav);
            var editor = Editor(importer);
            WithWindow(editor.CreateInspectorGUI(), root =>
            {
                var section = root.Q<NeziaMacroSection<NeziaSoundAsset.SourceEffect>>();
                section.AddMacro(Macro("telephone"));
                section.Q<Slider>().value = 0.7f;
                Assert.IsTrue(((UnityEditor.AssetImporters.AssetImporterEditor)editor).HasModified(), "Apply が押せない");
            });
            importer.SaveAndReimport();
            var clip = AssetDatabase.LoadAssetAtPath<NeziaAudioClip>(wav);
            Assert.AreEqual(176.83f, ((NeziaSoundAsset.HighPass)clip.Effects[0]).cutoff, 0.1f);
            importer = (NeziaAudioImporter)AssetImporter.GetAtPath(wav);
            var memo = SoundChain.Memos(importer._effects).Single();
            Assert.AreEqual((0.7f, 2), (memo.amount, importer._effects.Count(e => e.macro == memo)));
            StringAssert.Contains("telephone", File.ReadAllText(wav + ".meta"));
        }

        /// <summary>既定の Position (Post) のエフェクトも、実機と同じく試聴に掛かる。</summary>
        [Test]
        public void Preview_SendsPostEffects()
        {
            var sound = Make<NeziaRandomContainer>();
            sound.EditableEffects.Add(new NeziaSoundAsset.LowPass { cutoff = 500f });
            StringAssert.Contains(
                "\"effects\":[{\"position\":\"CHAIN_POSITION_PRE\",\"enabled\":true,\"lowPass\":{\"cutoff\":500.0",
                NeziaPreviewJson.BuildClipJson(sound));
        }

        // ─── 補助 ────────────────────────────────────────────────

        private (NeziaMixerAsset, NeziaMixerAsset.BusNode) Mixer()
        {
            var mixer = Make<NeziaMixerAsset>();
            var bus = new NeziaMixerAsset.BusNode { name = "BGM", parent = "", gain = 1f };
            mixer.EditableBuses.Add(bus);
            mixer.EditableBuses.Add(new NeziaMixerAsset.BusNode { name = "SE", parent = "", gain = 1f });
            return (mixer, bus);
        }

        private NeziaGameParameter Parameter(string name, float min, float max, float def)
        {
            var p = Make<NeziaGameParameter>();
            p.LogicalName = name;
            p.Configure(min, max, def);
            return p;
        }

        private T Make<T>() where T : ScriptableObject
        {
            var o = ScriptableObject.CreateInstance<T>();
            _objects.Add(o);
            return o;
        }

        private UnityEditor.Editor Editor(Object target)
        {
            var editor = UnityEditor.Editor.CreateEditor(target);
            _objects.Add(editor);
            return editor;
        }

        private static void WithWindow(VisualElement gui, System.Action<VisualElement> test)
        {
            var window = EditorWindow.CreateInstance<EditorWindow>();
            try
            {
                window.rootVisualElement.Add(gui);
                window.Show();
                test(window.rootVisualElement);
            }
            finally { window.Close(); }
        }

        private static void Click(VisualElement root, string text)
            => Click(root.Query<Button>().ToList().Single(b => b.text == text));

        private static void Click(Button button)
        {
            using var e = NavigationSubmitEvent.GetPooled();
            e.target = button;
            button.SendEvent(e);
        }
    }
}
