using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Nezia.Unity.Tests
{
    /// <summary>Mixer / BusMap がメモリから外れたとき、作ったバスだけが破棄されることの結合テスト。</summary>
    public sealed class NeziaBusReleaseTests
    {
        private readonly NeziaProfiler.BusInfo[] _infos = new NeziaProfiler.BusInfo[64];
        private readonly float[] _buffer = new float[8192];
        private readonly List<Object> _objects = new();

        [SetUp]
        public void SetUp()
        {
            NeziaEngine.Shutdown();
            NeziaEngine.Initialize();
            NeziaEngine.SetMasterVolumeScale(1f); // エディタがミュートでも測れるようにする
            NeziaProfiler.Enabled = true;
        }

        [TearDown]
        public void TearDown()
        {
            NeziaProfiler.Enabled = false;
            foreach (var o in _objects) Object.DestroyImmediate(o);
            _objects.Clear();
            NeziaEngine.Shutdown();
            NeziaEngine.Initialize();
#if UNITY_EDITOR
            NeziaEngine.SetMasterVolumeScale(UnityEditor.EditorUtility.audioMasterMute ? 0f : 1f);
#endif
        }

        [UnityTest]
        public IEnumerator ReloadingAMixer_DoesNotPileUpBuses()
        {
            for (int i = 0; i < 40; i++) // 既定の上限は 32
            {
                var mixer = Mixer("A", "B", "C");
                mixer.Build();
                Assert.IsTrue(mixer.Resolve("C").IsValid, $"{i} 回目");
                Object.DestroyImmediate(mixer);
                yield return null;
            }
            yield return ExpectBuses(1);
        }

        [UnityTest]
        public IEnumerator ReloadingABusMap_DoesNotPileUpBuses()
        {
            var map = Make<NeziaBusMap>();
            var resolved = (Dictionary<UnityEngine.Audio.AudioMixerGroup, NeziaBus>)
                typeof(NeziaBusMap).GetField("_resolved", Private).GetValue(map);
            // AudioMixerGroup はスクリプトから作れないので、解決済みの状態を直接作る。
            var key = (UnityEngine.Audio.AudioMixerGroup)
                System.Runtime.Serialization.FormatterServices.GetUninitializedObject(
                    typeof(UnityEngine.Audio.AudioMixerGroup));
            resolved[key] = NeziaBus.Create();
#if UNITY_EDITOR
            typeof(NeziaBusMap).GetField("_resolvedGeneration", Private).SetValue(map, NeziaEngine.Generation);
#endif
            yield return ExpectBuses(2);
            Object.DestroyImmediate(map);
            yield return ExpectBuses(1);
        }

        [UnityTest]
        public IEnumerator UnloadingAMixer_DoesNotDisturbOtherSounds()
        {
            var removed = Mixer("A", "B");
            removed.Build();
            var kept = Mixer("Bgm");
            var bgm = kept.Resolve("Bgm");
            bgm.Gain = 0.5f;

            var clip = NeziaAudioClip.CreateFromBytes(NeziaPlaybackTests.SineWav(0.5f));
            _objects.Add(clip);
            var go = new GameObject("NeziaBusReleaseTests");
            _objects.Add(go);
            var source = go.AddComponent<NeziaAudioSource>();
            source.playOnAwake = false;
            source.loop = true;
            source.sound = clip;
            source.outputBus = bgm;
            source.Play();

            using var capture = NeziaEngine.EnableMasterCapture();
            yield return Peak(capture);
            float before = _peak;
            Assert.Greater(before, 0.01f, "鳴っていない");
            Object.DestroyImmediate(removed);
            yield return Peak(capture);
            Assert.AreEqual(before, _peak, before * 0.05f);
            yield return ExpectBuses(2);
        }

        // ─── 補助 ────────────────────────────────────────────────

        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private float _peak;

        private T Make<T>() where T : ScriptableObject
        {
            var asset = ScriptableObject.CreateInstance<T>();
            _objects.Add(asset);
            return asset;
        }

        private NeziaMixerAsset Mixer(params string[] names)
        {
            var mixer = Make<NeziaMixerAsset>();
            var nodes = new List<NeziaMixerAsset.BusNode>();
            foreach (var n in names) nodes.Add(new NeziaMixerAsset.BusNode { name = n, parent = "", gain = 1f });
            typeof(NeziaMixerAsset).GetField("buses", Private).SetValue(mixer, nodes);
            return mixer;
        }

        /// <summary>エンジンにあるバスの本数 (マスターを含む) を確かめる。</summary>
        private IEnumerator ExpectBuses(int count)
        {
            yield return new WaitForSecondsRealtime(0.3f);
            NeziaProfiler.Update();
            Assert.AreEqual(count, NeziaProfiler.ReadBuses(_infos));
        }

        private IEnumerator Peak(NeziaMasterCapture capture)
        {
            yield return new WaitForSecondsRealtime(0.2f);
            while (capture.Read(_buffer, _buffer.Length) > 0) { }
            yield return new WaitForSecondsRealtime(0.1f);
            _peak = 0f;
            ulong n;
            while ((n = capture.Read(_buffer, _buffer.Length)) > 0)
                for (ulong i = 0; i < n; i++) _peak = Mathf.Max(_peak, Mathf.Abs(_buffer[i]));
        }
    }
}
