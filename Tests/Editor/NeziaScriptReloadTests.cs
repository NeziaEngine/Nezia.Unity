using System.Collections;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace Nezia.Unity.Editor.Tests
{
    /// <summary>
    /// Play Mode 中にスクリプトが再コンパイルされても、エンジンが動き続けること。
    /// 再コンパイルをまたぐと変数は消えるので、アセットと GameObject は名前で取り直す。
    /// </summary>
    public sealed class NeziaScriptReloadTests
    {
        private const string Dir = "Assets/NeziaScriptReloadTests";
        private const string StoppedKey = "NeziaScriptReloadTests.Stopped";

        /// <summary>再コンパイルのあと、OnEnable から API を呼べたか。</summary>
        public sealed class Probe : MonoBehaviour
        {
            [System.NonSerialized] public bool readyInOnEnable;
            private void OnEnable() => readyInOnEnable = NeziaEngine.IsInitialized;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (EditorApplication.isPlaying) yield return new ExitPlayMode();
            AssetDatabase.DeleteAsset(Dir);
            SessionState.EraseInt(StoppedKey);
        }

        [UnityTest]
        public IEnumerator PlayMode_SurvivesAScriptReload()
        {
            AssetDatabase.CreateFolder("Assets", "NeziaScriptReloadTests");
            foreach (var name in new[] { "ReloadA", "ReloadB" })
            {
                File.WriteAllBytes($"{Dir}/{name}.wav", NeziaAudioImporterTests.SilentWav(1, 48000 * 3));
                AssetDatabase.ImportAsset($"{Dir}/{name}.wav");
            }
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            yield return new EnterPlayMode();

            var source = new GameObject("ReloadSource").AddComponent<NeziaAudioSource>();
            new GameObject("ReloadProbe").AddComponent<Probe>();
            Assert.IsTrue(NeziaEngine.IsInitialized);
            // B を 2 番目に登録する。古い番号が残っていると、再コンパイルの後に別の音を指す。
            foreach (var name in new[] { "ReloadA", "ReloadB" })
            {
                source.sound = Clip(name);
                source.Play();
            }
            NeziaEngine.PostEvent("ReloadB"); // 止める人がいない音
            NeziaEngine.MasterVolume = 0.25f;
            SessionState.SetInt("NeziaScriptReloadTests.Generation", NeziaEngine.Generation);
            // パッケージの処理より後に登録したので、後で呼ばれる。
            AssemblyReloadEvents.beforeAssemblyReload +=
                () => SessionState.SetInt(StoppedKey, NeziaEngine.IsInitialized ? 1 : 2);
            yield return null;

            EditorUtility.RequestScriptReload();
            yield return new WaitForDomainReload();

            Assert.IsTrue(EditorApplication.isPlaying);
            Assert.AreEqual(2, SessionState.GetInt(StoppedKey, 0), "古いエンジンを止めていない");
            Assert.IsTrue(NeziaEngine.IsInitialized, "起動し直していない");
            Assert.IsTrue(GameObject.Find("ReloadProbe").GetComponent<Probe>().readyInOnEnable, "OnEnable で使えない");
            Assert.Greater(NeziaEngine.Generation, SessionState.GetInt("NeziaScriptReloadTests.Generation", 0),
                "古い番号と見分けられない");
            Assert.AreEqual(0.25f, typeof(NeziaEngine)
                .GetField("s_userMasterVolume", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null));
            Assert.AreEqual(1, Resources.FindObjectsOfTypeAll<NeziaEnginePump>().Length, "pump が残っている");
            yield return Frames();
            Assert.AreEqual(0u, NeziaEngine.ActiveSourceCount);

            var again = GameObject.Find("ReloadSource").GetComponent<NeziaAudioSource>();
            Assert.IsFalse(again.isPlaying);
            again.sound = Clip("ReloadB");
            again.Play();
            Assert.AreEqual(Clip("ReloadB").GetOrLoadBuffer(), Clip("ReloadB").GetOrLoadBuffer());
            NeziaEngine.PostEvent("ReloadA");
            yield return Frames();
            Assert.AreEqual(2u, NeziaEngine.ActiveSourceCount, "鳴らし直せない");
            LogAssert.NoUnexpectedReceived();

            yield return new ExitPlayMode();
            Assert.IsFalse(NeziaEngine.IsInitialized, "Play を抜けた後も動いている");
        }

        /// <summary>Play Mode の外では、再コンパイルしてもエンジンを起動しない。</summary>
        [UnityTest]
        public IEnumerator EditMode_DoesNotStartTheEngine()
        {
            EditorUtility.RequestScriptReload();
            yield return new WaitForDomainReload();
            Assert.IsFalse(NeziaEngine.IsInitialized);
        }

        private static NeziaAudioClip Clip(string name)
            => AssetDatabase.LoadAssetAtPath<NeziaAudioClip>($"{Dir}/{name}.wav");

        private static IEnumerator Frames()
        {
            for (double end = EditorApplication.timeSinceStartup + 0.3; EditorApplication.timeSinceStartup < end;)
                yield return null;
        }
    }
}
