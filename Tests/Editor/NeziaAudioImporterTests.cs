using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Nezia.Unity.Editor.Tests
{
    /// <summary>音声ファイルの import 設定で、鳴り方を変えられること。</summary>
    public sealed class NeziaAudioImporterTests
    {
        private const string Dir = "Assets/NeziaAudioImporterTests";
        private const string Wav = Dir + "/beep.wav";
        private const string Mixer = Dir + "/Mixer.asset";

        private byte[] _savedSettings;

        [SetUp]
        public void SetUp()
        {
            _savedSettings = File.Exists(NeziaAudioImportSettings.FilePath)
                ? File.ReadAllBytes(NeziaAudioImportSettings.FilePath)
                : null;
            Configure(NeziaAudioCompression.None);
            AssetDatabase.CreateFolder("Assets", "NeziaAudioImporterTests");
            AssetDatabase.CreateAsset(ScriptableObject.CreateInstance<NeziaMixerAsset>(), Mixer);
            File.WriteAllBytes(Wav, SilentWav());
            AssetDatabase.ImportAsset(Wav, ImportAssetOptions.ForceSynchronousImport);
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            Assert.IsInstanceOf<NeziaAudioImporter>(AssetImporter.GetAtPath(Wav));
        }

        [TearDown]
        public void TearDown()
        {
            AssetDatabase.DeleteAsset(Dir);
            if (_savedSettings != null) File.WriteAllBytes(NeziaAudioImportSettings.FilePath, _savedSettings);
            else File.Delete(NeziaAudioImportSettings.FilePath);
            NeziaAudioImportSettings.RegisterOnLoad();
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
        }

        [Test]
        public void Compression_IsAppliedOnImport_AndFollowsTheSetting()
        {
            const int blocks = 8; // 480 フレーム = 64 フレーム × 7.5
            var source = File.ReadAllBytes(Wav);
            CollectionAssert.AreEqual(source, Clip().Encoded.ToArray());
            Assert.AreEqual(0, Clip().CompressedLayers);

            foreach (var (compression, layers, blockBytes) in new[]
                     {
                         (NeziaAudioCompression.Low, 1, 32),
                         (NeziaAudioCompression.Medium, 2, 40),
                         (NeziaAudioCompression.High, 3, 60),
                     })
            {
                Configure(compression);
                Assert.AreEqual(layers, Clip().CompressedLayers, compression.ToString());
                Assert.AreEqual(32 + blocks * blockBytes, Clip().Encoded.Length, compression.ToString());
                Assert.AreEqual((480, 1, 48000), (Clip().TotalSamples, Clip().Channels, Clip().SampleRate));
            }

            Configure(NeziaAudioCompression.None);
            CollectionAssert.AreEqual(source, Clip().Encoded.ToArray());
        }

        [Test]
        public void EncodedData_IsAHiddenPartOfTheClip()
        {
            // byte[] に戻すと、C# のヒープが音声のぶんだけ広がったままになる。
            var data = Clip().encodedData;
            Assert.AreEqual(Wav, AssetDatabase.GetAssetPath(data));
            Assert.AreEqual(Clip(), AssetDatabase.LoadMainAssetAtPath(Wav));
            CollectionAssert.DoesNotContain(AssetDatabase.LoadAllAssetRepresentationsAtPath(Wav), data);
        }

        [Test]
        public void Compression_IsOnByDefault()
        {
            File.Delete(NeziaAudioImportSettings.FilePath);
            NeziaAudioImportSettings.RegisterOnLoad();
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            Assert.AreEqual(3, Clip().CompressedLayers);
        }

        [Test]
        public void Compression_CanDifferPerPlatform()
        {
            var active = BuildPipeline.GetBuildTargetGroup(EditorUserBuildSettings.activeBuildTarget) switch
            {
                BuildTargetGroup.Android => NeziaAudioPlatform.Android,
                BuildTargetGroup.iOS => NeziaAudioPlatform.IOS,
                _ => NeziaAudioPlatform.Standalone,
            };
            var other = active == NeziaAudioPlatform.Android ? NeziaAudioPlatform.IOS : NeziaAudioPlatform.Android;

            Configure(NeziaAudioCompression.High, (other, NeziaAudioCompression.Low));
            Assert.AreEqual(3, Clip().CompressedLayers);
            Assert.AreEqual(" --storage adpcm --max-layer high", NeziaAudioImportSettings.PreviewLoadFlags());

            Configure(NeziaAudioCompression.High, (active, NeziaAudioCompression.Low));
            Assert.AreEqual(1, Clip().CompressedLayers);
            Assert.AreEqual(" --storage adpcm --max-layer base", NeziaAudioImportSettings.PreviewLoadFlags());
        }

        [Test]
        public void ChangingAnotherPlatform_DoesNotReimport()
        {
            var active = BuildPipeline.GetBuildTargetGroup(EditorUserBuildSettings.activeBuildTarget);
            var other = active == BuildTargetGroup.Android ? NeziaAudioPlatform.IOS : NeziaAudioPlatform.Android;
            var before = AssetDatabase.GetAssetDependencyHash(Wav);
            Configure(NeziaAudioCompression.None, (other, NeziaAudioCompression.Low));
            Assert.AreEqual(before, AssetDatabase.GetAssetDependencyHash(Wav));
            Configure(NeziaAudioCompression.High);
            Assert.AreNotEqual(before, AssetDatabase.GetAssetDependencyHash(Wav));
        }

        [Test]
        public void Compression_KeepsTheFile_WhenThereAreTooManyChannels()
        {
            var source = SilentWav(channels: 9);
            File.WriteAllBytes(Wav, source);
            Configure(NeziaAudioCompression.High);
            Assert.AreEqual(9, Clip().Channels);
            CollectionAssert.AreEqual(source, Clip().Encoded.ToArray());
        }

        [Test]
        public void Compression_KeepsTheFile_WhenItCannotBeRead()
        {
            // 音声として読めないファイルでも、import は止めない。
            File.WriteAllBytes(Wav, new byte[] { 1, 2, 3, 4 });
            Configure(NeziaAudioCompression.High);
            Assert.AreEqual(4, Clip().Encoded.Length);
        }

        [Test]
        public void Importer_MirrorsEveryAcousticField()
        {
            Assert.IsNotEmpty(NeziaAudioImporter.SettingFields);
            var clip = ScriptableObject.CreateInstance<NeziaAudioClip>();
            var importer = (NeziaAudioImporter)AssetImporter.GetAtPath(Wav);
            var assetDefaults = new SerializedObject(clip);
            var importerDefaults = new SerializedObject(importer);
            foreach (var (a, i) in NeziaAudioImporter.SettingFields)
            {
                Assert.IsNotNull(i, $"NeziaAudioImporter に {a.Name} が無い");
                Assert.AreEqual(a.FieldType, i.FieldType, a.Name);
                Assert.AreEqual(
                    a.GetCustomAttribute<TooltipAttribute>()?.tooltip, i.GetCustomAttribute<TooltipAttribute>()?.tooltip, a.Name);
                var (ra, ri) = (a.GetCustomAttribute<UnityEngine.RangeAttribute>(), i.GetCustomAttribute<UnityEngine.RangeAttribute>());
                Assert.AreEqual((ra?.min, ra?.max), (ri?.min, ri?.max), a.Name);
                Assert.IsTrue(SerializedProperty.DataEquals(
                    assetDefaults.FindProperty(a.Name), importerDefaults.FindProperty(a.Name)), $"{a.Name} の既定値が違う");
            }
            Object.DestroyImmediate(clip);
        }

        [Test]
        public void ImportSettings_ReachTheClip_AndSurviveReimport()
        {
            Edit(so =>
            {
                so.FindProperty("_volume").floatValue = 0.25f;
                so.FindProperty("_loop").boolValue = true;
                so.FindProperty("_spatialBlend").floatValue = 1f;
                so.FindProperty("_maxDistance").floatValue = 20f;
                so.FindProperty("_cone.enabled").boolValue = true;
                so.FindProperty("_outputMixerAsset").objectReferenceValue = Load<NeziaMixerAsset>(Mixer);
                so.FindProperty("_outputBusName").stringValue = "SFX";
                var effects = so.FindProperty("_effects");
                effects.arraySize = 1;
                effects.GetArrayElementAtIndex(0).managedReferenceValue = new NeziaSoundAsset.LowPass { cutoff = 800f };
                var sends = so.FindProperty("_sends");
                sends.arraySize = 1;
                sends.GetArrayElementAtIndex(0).FindPropertyRelative("targetBus").stringValue = "Reverb";
            });
            Check();
            // アセットを読み込み直しても、強制的に import し直しても残る (.meta に入っている)。
            Resources.UnloadAsset(Load<NeziaAudioClip>(Wav));
            Check();
            AssetDatabase.ImportAsset(Wav, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
            Check();

            static void Check()
            {
                var clip = Load<NeziaAudioClip>(Wav);
                Assert.AreEqual(0.25f, clip.Volume);
                Assert.IsTrue(clip.Loop);
                Assert.IsTrue(clip.IsSpatial);
                Assert.AreEqual(20f, clip.MaxDistance);
                Assert.IsTrue(clip.Cone.enabled);
                Assert.AreEqual(Load<NeziaMixerAsset>(Mixer), clip.OutputMixerAsset);
                Assert.AreEqual("SFX", clip.OutputBusName);
                Assert.AreEqual(800f, ((NeziaSoundAsset.LowPass)clip.Effects.Single()).cutoff);
                Assert.AreEqual("Reverb", clip.Sends.Single().targetBus);
                Assert.Greater(clip.TotalSamples, 0);
            }
        }

        [Test]
        public void ReferencesSurvive_WhenTheMixerIsImportedLater()
        {
            // clone した直後など、参照先がまだ無いときに import されても、後から来れば参照が戻る。
            Edit(so => so.FindProperty("_outputMixerAsset").objectReferenceValue = Load<NeziaMixerAsset>(Mixer));
            var hidden = Path.Combine(Path.GetTempPath(), "nezia-hidden-mixer");
            File.Copy(Mixer, hidden, true);
            File.Copy(Mixer + ".meta", hidden + ".meta", true);
            File.Delete(Mixer);
            File.Delete(Mixer + ".meta");
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            AssetDatabase.ImportAsset(Wav, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
            Assert.IsTrue(Load<NeziaAudioClip>(Wav).OutputMixerAsset == null);

            File.Move(hidden, Mixer);
            File.Move(hidden + ".meta", Mixer + ".meta");
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            Resources.UnloadAsset(Load<NeziaAudioClip>(Wav));
            Assert.IsTrue(Load<NeziaAudioClip>(Wav).OutputMixerAsset != null);
        }

        [Test]
        public void ChangingSettings_InvalidatesTheNativeRegistration()
        {
            // 鳴らした後 (Play モード中など) に設定を変えても、次の再生から効く。
            var registered = typeof(NeziaSoundAsset).GetField("_registered", BindingFlags.Instance | BindingFlags.NonPublic);
            var clip = Load<NeziaAudioClip>(Wav);
            registered.SetValue(clip, true);
            Edit(so => so.FindProperty("_volume").floatValue = 0.5f);
            Assert.AreEqual(0.5f, Load<NeziaAudioClip>(Wav).Volume);
            Assert.IsFalse((bool)registered.GetValue(Load<NeziaAudioClip>(Wav)));
            Assert.IsTrue(clip != null && clip.Volume == 0.5f, "持っている参照も新しい値になる");
        }

        [Test]
        public void Inspector_EditsInTheImporterOnly()
        {
            var importer = UnityEditor.Editor.CreateEditor(AssetImporter.GetAtPath(Wav));
            var clip = UnityEditor.Editor.CreateEditor(Load<NeziaAudioClip>(Wav));
            try
            {
                var gui = importer.CreateInspectorGUI();
                var shown = Bindings(gui);
                StringAssert.StartsWith("圧縮なし", gui.Q<HelpBox>().text);
                CollectionAssert.IsSubsetOf(NeziaAudioImporter.SettingFields.Select(f => f.asset.Name), shown);
                CollectionAssert.Contains(shown, "logicalName");
                CollectionAssert.AreEqual(
                    new[] { "m_Script", "sampleRate", "channels", "totalSamples" },
                    Bindings(clip.CreateInspectorGUI().Q("default-inspector")));
            }
            finally
            {
                Object.DestroyImmediate(importer);
                Object.DestroyImmediate(clip);
            }
        }

        [Test]
        public void EffectDrawer_ChoosesTheKind_AndSplitsSharedEntries()
        {
            var container = ScriptableObject.CreateInstance<NeziaRandomContainer>();
            var window = EditorWindow.CreateInstance<EditorWindow>();
            try
            {
                var so = new SerializedObject(container);
                var list = so.FindProperty("_effects");
                list.arraySize = 1;
                so.ApplyModifiedProperties();
                window.Show();
                var gui = Draw(0);
                var popup = gui.Q<PopupField<string>>();
                CollectionAssert.AreEqual(new[] { "(種類を選ぶ)", "Low Pass", "High Pass" }, popup.choices);
                popup.value = "Low Pass";
                Assert.IsInstanceOf<NeziaSoundAsset.LowPass>(container.Effects[0]);
                CollectionAssert.AreEqual(new[] { "enabled", "cutoff", "q" },
                    Bindings(gui).Select(b => b.Split('.').Last()));

                // 「+」と同じ操作。末尾の参照が写っても、描画した時点で別の要素になる。
                list.arraySize = 2;
                so.ApplyModifiedProperties();
                Draw(1).Q<PopupField<string>>().value = "High Pass";
                Assert.IsInstanceOf<NeziaSoundAsset.LowPass>(container.Effects[0]);
                Assert.IsInstanceOf<NeziaSoundAsset.HighPass>(container.Effects[1]);

                VisualElement Draw(int i)
                {
                    so.Update();
                    var g = new NeziaSourceEffectDrawer().CreatePropertyGUI(list.GetArrayElementAtIndex(i));
                    window.rootVisualElement.Add(g);
                    return g;
                }
            }
            finally
            {
                window.Close();
                Object.DestroyImmediate(container);
            }
        }

        // ─── 補助 ────────────────────────────────────────────────

        private static T Load<T>(string path) where T : Object => AssetDatabase.LoadAssetAtPath<T>(path);

        private static List<string> Bindings(VisualElement root)
            => root.Query<PropertyField>().ToList().Select(f => f.bindingPath).ToList();

        private static void Edit(System.Action<SerializedObject> edit)
        {
            var importer = AssetImporter.GetAtPath(Wav);
            var so = new SerializedObject(importer);
            edit(so);
            so.ApplyModifiedProperties();
            importer.SaveAndReimport();
        }

        private static NeziaAudioClip Clip() => Load<NeziaAudioClip>(Wav);

        private static void Configure(
            NeziaAudioCompression compression,
            params (NeziaAudioPlatform platform, NeziaAudioCompression compression)[] overrides)
        {
            var settings = NeziaAudioImportSettings.Load();
            settings.compression = compression;
            settings.platformOverrides.Clear();
            foreach (var (p, c) in overrides)
                settings.platformOverrides.Add(new NeziaAudioImportSettings.PlatformOverride { platform = p, compression = c });
            settings.SaveAndReimport();
            Object.DestroyImmediate(settings);
        }

        internal static byte[] SilentWav(int channels = 1)
        {
            const int frames = 480;
            var dataBytes = frames * channels * 2;
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            w.Write("RIFF".ToCharArray());
            w.Write(36 + dataBytes);
            w.Write("WAVEfmt ".ToCharArray());
            w.Write(16);
            w.Write((short)1);
            w.Write((short)channels);
            w.Write(48000);
            w.Write(96000 * channels);
            w.Write((short)(channels * 2));
            w.Write((short)16);
            w.Write("data".ToCharArray());
            w.Write(dataBytes);
            w.Write(new byte[dataBytes]);
            w.Flush();
            return ms.ToArray();
        }
    }
}
