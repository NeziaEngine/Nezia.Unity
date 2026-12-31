#if UNITY_EDITOR && NEZIA_TESTS_ASSETBUNDLE
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace Nezia.Unity.Tests
{
    /// <summary>
    /// <c>AssetBundle.Unload(true)</c> で外れたアセットが、ネイティブに何も残さないことの結合テスト。
    /// この外れ方では <c>OnDisable</c> が呼ばれない (Addressables の解放も同じ)。
    /// </summary>
    [PrebuildSetup(typeof(NeziaAssetBundleTests.BuildBundle))]
    public sealed class NeziaAssetBundleTests
    {
        private const string BundleDir = "Temp/NeziaAssetBundleTests";
        private const string BundleName = "nezia-test";

        private readonly NeziaProfiler.BusInfo[] _infos = new NeziaProfiler.BusInfo[64];
        private AssetBundle _bundle;

        [SetUp]
        public void SetUp()
        {
            NeziaEngine.Shutdown();
            NeziaEngine.Initialize();
            NeziaProfiler.Enabled = true;
        }

        [TearDown]
        public void TearDown()
        {
            NeziaProfiler.Enabled = false;
            if (_bundle != null) _bundle.Unload(true);
            // Unload(false) の後に残ったアセットを、次のテストに持ち越さない (名前が重なる)。
            foreach (var o in Resources.FindObjectsOfTypeAll<ScriptableObject>())
                if (o.name.StartsWith("Bundle") && !AssetDatabase.Contains(o)) Object.DestroyImmediate(o, true);
            NeziaEngine.Shutdown();
            NeziaEngine.Initialize();
        }

        [UnityTest]
        public IEnumerator UnloadingABundle_LeavesNothingInTheEngine([Values] bool keepReference)
        {
            yield return Wait();
            ulong before = NeziaEngine.GetMemoryStats().BuffersBytes;
            var kept = new List<Object>();
            for (int i = 0; i < 20; i++) // Mixer は 1 回に 2 本。既定の上限は 32
            {
                var assets = Load();
                if (keepReference) kept.AddRange(assets);
                Assert.IsTrue(Find<NeziaMixerAsset>(assets).Resolve("B").IsValid, $"{i} 回目");
                NeziaEngine.PostEvent("BundleEvent");
                Assert.Greater(NeziaEngine.GetMemoryStats().BuffersBytes, before, "読み込めていない");
                _bundle.Unload(true);
                yield return null;
                yield return null;
            }
            yield return Wait();
            // 番号の表が一度広がる分 (数十バイト) は残ってよい。
            Assert.Less(NeziaEngine.GetMemoryStats().BuffersBytes, before + 1024, "音声データが残っている");
            NeziaProfiler.Update();
            Assert.AreEqual(1, NeziaProfiler.ReadBuses(_infos), "マスター以外のバスが残っている");
            Assert.AreEqual(0u, NeziaEngine.ActiveSourceCount, "鳴らしていたループ音が残っている");
        }

        /// <summary>ロードの途中で外しても落ちず、待っている側はキャンセルされ、何も残らない。</summary>
        [UnityTest]
        public IEnumerator UnloadingABundle_WhileLoading_Cancels()
        {
            yield return Wait();
            ulong before = NeziaEngine.GetMemoryStats().BuffersBytes;
            int cancelled = 0;
            for (int i = 0; i < 20; i++)
            {
                LoadEvent(Find<NeziaEventAsset>(Load()));
                _bundle.Unload(true);
                if (i % 2 == 0) yield return null;
            }
            yield return Wait();
            Assert.AreEqual(20, cancelled);
            Assert.Less(NeziaEngine.GetMemoryStats().BuffersBytes, before + 1024, "音声データが残っている");

            async void LoadEvent(NeziaEventAsset e)
            {
                try { await e.LoadAsync(); }
                catch (System.OperationCanceledException) { cancelled++; }
            }
        }

        /// <summary>外れたゲームパラメータの枠が返り、名前は読み直したアセットを指す。</summary>
        [UnityTest]
        public IEnumerator UnloadingABundle_ReturnsTheGameParameter()
        {
            for (int i = 0; i < 200; i++) // 既定の上限は 128
            {
                Load();
                Assert.IsTrue(NeziaEngine.SetParameter("BundleParameter", 1f), $"{i} 回目");
                _bundle.Unload(true);
                if (i % 20 == 19) yield return Wait();
            }
            LogAssert.NoUnexpectedReceived();
        }

        /// <summary>外してすぐ読み直しても、名前は新しいアセットを指す (古い登録と重複しない)。</summary>
        [UnityTest]
        public IEnumerator ReloadingInTheSameFrame_RebindsTheName()
        {
            Load();
            NeziaEngine.PostEvent("BundleEvent");
            yield return Wait();
            _bundle.Unload(true);
            Load();
            NeziaEngine.PostEvent("BundleEvent"); // 重複の警告が出ると、下の NoUnexpectedReceived で失敗する
            yield return Wait();
            NeziaEngine.StopAll();
            yield return Wait();
            Assert.AreEqual(0u, NeziaEngine.ActiveSourceCount);
            NeziaEngine.PostEvent("BundleEvent");
            yield return Wait();
            Assert.AreEqual(1u, NeziaEngine.ActiveSourceCount, "読み直した Event が鳴っていない");
            LogAssert.NoUnexpectedReceived();
        }

        /// <summary>読み込んだだけの音と Event も、使われなくなれば外れる。</summary>
        [UnityTest]
        public IEnumerator UnusedAssets_AreUnloaded_WhenNeverPlayed()
        {
            Load();
            yield return UnloadUnused();
            Assert.AreEqual(0, CountLoaded<NeziaAudioClip>("BundleClip"), "音声");
            Assert.AreEqual(0, CountLoaded<NeziaEventAsset>("BundleEvent"), "Event");
        }

        /// <summary>鳴らした音も、使われなくなれば外れる。Switch Group だけは今の値と一緒に残る。</summary>
        [UnityTest]
        public IEnumerator UnusedAssets_AreUnloaded_AfterPlayingThroughASwitch()
        {
            LoadAndPlay("BundleEvent");
            yield return Wait();
            Assert.AreEqual(1u, NeziaEngine.ActiveSourceCount);
            NeziaEngine.StopAll();
            yield return UnloadUnused();
            Assert.AreEqual(1, CountLoaded<NeziaSwitchGroup>("BundleGroup"), "Switch Group");
            Assert.AreEqual(0, CountLoaded<NeziaSwitchContainer>("BundleSwitch"), "Switch Container");
            Assert.AreEqual(0, CountLoaded<NeziaMixerAsset>("BundleMixer"), "Mixer");
            Assert.AreEqual(0, CountLoaded<NeziaEventAsset>("BundleEvent"), "Event");
            NeziaProfiler.Update();
            Assert.AreEqual(1, NeziaProfiler.ReadBuses(_infos));
        }

        /// <summary>参照を持っているアセットは外れず、名前でも鳴らせる。</summary>
        [UnityTest]
        public IEnumerator ReferencedAssets_StayCallableByName()
        {
            var kept = Find<NeziaEventAsset>(Load());
            yield return UnloadUnused();
            NeziaEngine.PostEvent("BundleEvent");
            yield return Wait();
            Assert.AreEqual(1u, NeziaEngine.ActiveSourceCount);
            System.GC.KeepAlive(kept);
        }

        /// <summary>外れた Container の分が、残っている Switch Group にたまらない。</summary>
        [Test]
        public void Dependents_DoNotPileUp()
        {
            var dependents = new NeziaDependents();
            for (int i = 0; i < 1000; i++)
            {
                var asset = ScriptableObject.CreateInstance<NeziaEventAsset>();
                dependents.Add(asset);
                Object.DestroyImmediate(asset);
            }
            Assert.LessOrEqual(dependents.Count, 16);
        }

        // ─── 補助 ────────────────────────────────────────────────

        private static IEnumerator Wait() { yield return new WaitForSecondsRealtime(0.2f); }

        private ScriptableObject[] Load()
        {
            _bundle = AssetBundle.LoadFromFile(Path.Combine(BundleDir, BundleName));
            Assert.IsNotNull(_bundle);
            return _bundle.LoadAllAssets<ScriptableObject>();
        }

        // 参照をローカル変数に残さないため、別のメソッドにする。
        private void LoadAndPlay(string name)
        {
            Load();
            NeziaEngine.PostEvent(name);
        }

        private IEnumerator UnloadUnused()
        {
            _bundle.Unload(false);
            yield return Wait();
            yield return Resources.UnloadUnusedAssets();
            yield return Wait();
        }

        private static T Find<T>(ScriptableObject[] assets) where T : ScriptableObject
        {
            foreach (var a in assets) if (a is T t) return t;
            return null;
        }

        private static int CountLoaded<T>(string name) where T : Object
        {
            int n = 0;
            foreach (var o in Resources.FindObjectsOfTypeAll<T>()) if (o.name == name) n++;
            return n;
        }

        /// <summary>再生モードに入る前に、テスト用のアセットから AssetBundle を作る。</summary>
        public sealed class BuildBundle : IPrebuildSetup
        {
            private const string Dir = "Assets/NeziaAssetBundleTestsTemp";

            public void Setup()
            {
                Directory.CreateDirectory(Dir);
                try
                {
                    File.WriteAllBytes($"{Dir}/BundleClip.wav", NeziaPlaybackTests.SineWav(0.5f));
                    AssetDatabase.ImportAsset($"{Dir}/BundleClip.wav");
                    var clip = AssetDatabase.LoadAssetAtPath<NeziaAudioClip>($"{Dir}/BundleClip.wav");

                    var parameter = Create<NeziaGameParameter>("BundleParameter");
                    var curve = AnimationCurve.Linear(0f, 0f, 1f, 0f);
                    var mixer = Create<NeziaMixerAsset>("BundleMixer", ("buses", new List<NeziaMixerAsset.BusNode>
                    {
                        new()
                        {
                            name = "A", parent = "", gain = 1f,
                            parameters = { new NeziaBusParameter { parameter = parameter, curve = curve } },
                        },
                        new() { name = "B", parent = "A", gain = 1f },
                    }));
                    var random = Create<NeziaRandomContainer>("BundleRandom",
                        ("children", new NeziaSoundAsset[] { clip }),
                        ("_loop", true),
                        ("_parameters", new List<NeziaSoundParameter> { new() { parameter = parameter, curve = curve } }),
                        ("_outputMixerAsset", mixer), ("_outputBusName", "B"));
                    var group = Create<NeziaSwitchGroup>("BundleGroup", ("_values", new List<string> { "X" }));
                    var sw = Create<NeziaSwitchContainer>("BundleSwitch", ("_group", group), ("_defaultSound", random));
                    var snapshot = Create<NeziaSnapshotAsset>("BundleSnapshot", ("mixer", mixer));
                    Create<NeziaEventAsset>("BundleEvent", ("_actions", new List<NeziaEventAction>
                    {
                        new() { type = NeziaEventActionType.Play, sound = sw },
                        new() { type = NeziaEventActionType.ApplySnapshot, snapshot = snapshot },
                    }));
                    AssetDatabase.SaveAssets();

                    var names = new List<string>();
                    foreach (var guid in AssetDatabase.FindAssets("", new[] { Dir }))
                        names.Add(AssetDatabase.GUIDToAssetPath(guid));
                    Directory.CreateDirectory(BundleDir);
                    var build = new AssetBundleBuild { assetBundleName = BundleName, assetNames = names.ToArray() };
                    Assert.IsNotNull(BuildPipeline.BuildAssetBundles(BundleDir, new[] { build },
                        BuildAssetBundleOptions.None, EditorUserBuildSettings.activeBuildTarget));
                }
                finally { AssetDatabase.DeleteAsset(Dir); }
            }

            private static T Create<T>(string name, params (string, object)[] fields) where T : ScriptableObject
            {
                var asset = ScriptableObject.CreateInstance<T>();
                foreach (var (field, value) in fields)
                {
                    FieldInfo info = null;
                    for (var t = typeof(T); info == null; t = t.BaseType)
                        info = t.GetField(field, BindingFlags.Instance | BindingFlags.NonPublic
                            | BindingFlags.Public | BindingFlags.DeclaredOnly);
                    info.SetValue(asset, value);
                }
                AssetDatabase.CreateAsset(asset, $"{Dir}/{name}.asset");
                return asset;
            }
        }
    }
}
#endif
