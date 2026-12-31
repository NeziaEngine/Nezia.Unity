using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
#if UNITY_EDITOR
using System.IO;
using UnityEditor;
#endif

namespace Nezia.Unity.Tests
{
    /// <summary>
    /// 実際に import した音声ファイルの読み込み。元データの解放はビルドだけの動作なので、アプリでも実行すること。
    /// </summary>
    [PrebuildSetup(typeof(NeziaImportedClipTests.Assets))]
    [PostBuildCleanup(typeof(NeziaImportedClipTests.Assets))]
    public sealed class NeziaImportedClipTests
    {
        private const string Name = "NeziaImportedClipTests";
        private const string DataName = Name + " (encoded)"; // NeziaAudioImporter が付ける名前

        [SetUp]
        public void SetUp()
        {
            NeziaEngine.Shutdown();
            NeziaEngine.Initialize();
        }

        [TearDown]
        public void TearDown()
        {
            NeziaEngine.Shutdown();
            NeziaEngine.Initialize();
        }

        /// <summary>読み込むと元データが外れ、アセットを外して読み直せば、また鳴らせる。</summary>
        [UnityTest]
        public IEnumerator Data_IsReleasedAfterLoading_AndComesBackWithTheAsset([Values] bool async)
        {
            ulong before = NeziaEngine.GetMemoryStats().BuffersBytes;
            for (int i = 0; i < 3; i++)
            {
                yield return LoadAndPlay(async);
                yield return Resources.UnloadUnusedAssets();
                yield return new WaitForSecondsRealtime(0.1f);
                Assert.AreEqual(0, Count<NeziaAudioClip>(Name), "使われなくなったクリップが残っている");
                Assert.Less(NeziaEngine.GetMemoryStats().BuffersBytes, before + 4096, "音声データが残っている");
            }
            LogAssert.NoUnexpectedReceived();
        }

        // 参照をテスト本体に残さないため、別のメソッドにする。
        private static IEnumerator LoadAndPlay(bool async)
        {
            var clip = Resources.Load<NeziaAudioClip>(Name);
            Assert.IsNotNull(clip);
            Assert.AreEqual(48000, clip.SampleRate);
            Assert.Greater(clip.CompressedLayers, 0, "既定の設定で圧縮されていない");
            Assert.AreEqual(1, Count<TextAsset>(DataName));
            if (async)
            {
                bool done = false, ok = false;
                Run();
                float end = Time.realtimeSinceStartup + 10f;
                while (!done && Time.realtimeSinceStartup < end) yield return null;
                Assert.IsTrue(ok);

                async void Run()
                {
                    ok = await clip.LoadAsync();
                    done = true;
                }
            }
            var go = new GameObject();
            var src = go.AddComponent<NeziaAudioSource>();
            src.sound = clip;
            src.volume = 0.05f;
            src.Play();
            Assert.IsTrue(src.isPlaying);
            Assert.AreEqual(Application.isEditor, clip.Encoded.Length > 0);
            if (!Application.isEditor) Assert.AreEqual(0, Count<TextAsset>(DataName), "元データが残っている");
            src.Stop();
            Object.DestroyImmediate(go);
            yield return null;
        }

        private static int Count<T>(string name) where T : Object
            => Resources.FindObjectsOfTypeAll<T>().Count(o => o.name == name);

        public sealed class Assets : IPrebuildSetup, IPostBuildCleanup
        {
#if UNITY_EDITOR
            private const string Dir = "Assets/NeziaImportedClipTestsTemp";
#endif

            public void Setup()
            {
#if UNITY_EDITOR
                Directory.CreateDirectory(Dir + "/Resources");
                var path = $"{Dir}/Resources/{Name}.wav";
                File.WriteAllBytes(path, NeziaPlaybackTests.SineWav(0.5f));
                AssetDatabase.ImportAsset(path);
                AssetDatabase.Refresh();
#endif
            }

            public void Cleanup()
            {
#if UNITY_EDITOR
                AssetDatabase.DeleteAsset(Dir);
#endif
            }
        }
    }
}
