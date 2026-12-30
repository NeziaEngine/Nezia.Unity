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

        /// <summary>片付けのための控えが、使われなくなったアセットを握り続けない。</summary>
        [UnityTest]
        public IEnumerator WatchingAnAsset_DoesNotKeepItLoaded()
        {
            LoadAndPlay("BundleRandom");
            yield return Wait();
            _bundle.Unload(false);
            NeziaEngine.StopAll();
            yield return Wait();
            yield return Resources.UnloadUnusedAssets();
            yield return Wait();
            Assert.AreEqual(0, CountLoaded<NeziaMixerAsset>("BundleMixer"));
            Assert.AreEqual(0, CountLoaded<NeziaRandomContainer>("BundleRandom"));
            NeziaProfiler.Update();
            Assert.AreEqual(1, NeziaProfiler.ReadBuses(_infos));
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
            var assets = Load();
            NeziaEngine.PostEvent(name);
            // 未登録のアセットは名前の表が参照している。ここで確かめたいのは控えのほうなので、外しておく。
            foreach (var a in assets) if (a is INeziaNamedAsset named) NeziaNames.Remove(named);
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

                    var mixer = Create<NeziaMixerAsset>("BundleMixer", ("buses", new List<NeziaMixerAsset.BusNode>
                    {
                        new() { name = "A", parent = "", gain = 1f },
                        new() { name = "B", parent = "A", gain = 1f },
                    }));
                    var random = Create<NeziaRandomContainer>("BundleRandom",
                        ("children", new NeziaSoundAsset[] { clip }),
                        ("_loop", true), ("_outputMixerAsset", mixer), ("_outputBusName", "B"));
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
