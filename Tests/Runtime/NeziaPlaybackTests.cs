using System;
using System.Collections;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Nezia.Unity.Tests
{
    /// <summary>
    /// 再生経路 (Clip の登録 → エミッターの上書き → nezia_sound_play) の結合テスト。
    /// 実際に音を鳴らし、自然終了の通知とループの上書きが効くことを確かめる。
    /// </summary>
    public sealed class NeziaPlaybackTests
    {
        private NeziaAudioClip _clip;
        private GameObject _go;

        [SetUp]
        public void SetUp()
        {
            NeziaEngine.Initialize();
            _clip = NeziaAudioClip.CreateFromBytes(SineWav(0.05f));
            _go = new GameObject("NeziaPlaybackTests");
        }

        [TearDown]
        public void TearDown()
        {
            UnityEngine.Object.Destroy(_go);
            UnityEngine.Object.Destroy(_clip);
        }

        [UnityTest]
        public IEnumerator ClipCentric_FinishesNaturally()
        {
            var src = NewSource(_clip, useClipDefaults: true);
            src.Play();
            Assert.IsTrue(src.isPlaying);
            yield return WaitUntil(() => !src.isPlaying, 2f);
            Assert.IsFalse(src.isPlaying, "50 ms のクリップは自然終了する");
        }

        [UnityTest]
        public IEnumerator ClipCentric_LoopOverrideKeepsPlaying()
        {
            var src = NewSource(_clip, useClipDefaults: true);
            src.loop = true; // Clip はループしないが、Source の上書きでループする
            src.Play();
            yield return new WaitForSecondsRealtime(0.3f);
            Assert.IsTrue(src.isPlaying, "ループの上書きが効いていない");
            src.Stop();
            Assert.IsFalse(src.isPlaying);
        }

        [UnityTest]
        public IEnumerator Compatibility_SourceValuesAreFinal()
        {
            var src = NewSource(_clip, useClipDefaults: false);
            src.loop = false;
            src.Play();
            yield return WaitUntil(() => !src.isPlaying, 2f);
            Assert.IsFalse(src.isPlaying, "互換モードでも自然終了する");

            src.loop = true;
            src.Play();
            yield return new WaitForSecondsRealtime(0.3f);
            Assert.IsTrue(src.isPlaying, "互換モードの loop が効いていない");
            src.Stop();
        }

        [UnityTest]
        public IEnumerator RandomContainer_PlaysAChildAndFinishes()
        {
            var container = ScriptableObject.CreateInstance<NeziaRandomContainer>();
            container.children = new NeziaSoundAsset[] { _clip, _clip };
            try
            {
                var src = NewSource(container, useClipDefaults: true);
                for (int i = 0; i < 3; i++)
                {
                    src.Play();
                    Assert.IsTrue(src.isPlaying);
                    yield return WaitUntil(() => !src.isPlaying, 2f);
                    Assert.IsFalse(src.isPlaying, "Container の再生も自然終了を通知する");
                }
            }
            finally
            {
                UnityEngine.Object.Destroy(container);
            }
        }

        [UnityTest]
        public IEnumerator StopAll_EndsLoopingSource()
        {
            // ループ再生は自然終了しないが、StopAll で終わったことが通知 (EVENT_ENDED) で届く。
            var src = NewSource(_clip, useClipDefaults: true);
            src.loop = true;
            src.Play();
            yield return new WaitForSecondsRealtime(0.1f);
            Assert.IsTrue(src.isPlaying);
            NeziaEngine.StopAll();
            yield return WaitUntil(() => !src.isPlaying, 2f);
            Assert.IsFalse(src.isPlaying, "StopAll で終わった再生が isPlaying に反映されない");
        }

        [UnityTest]
        public IEnumerator Replay_IgnoresEndOfPreviousPlaying()
        {
            // 鳴らし直すと前の再生は止まり、その終了通知で新しい再生が止まったことにはならない。
            var src = NewSource(_clip, useClipDefaults: true);
            src.loop = true;
            src.Play();
            yield return null;
            src.Play();
            yield return new WaitForSecondsRealtime(0.2f);
            Assert.IsTrue(src.isPlaying, "前の再生の終了で新しい再生が止まった扱いになった");
            src.Stop();
        }

        private NeziaAudioSource NewSource(NeziaSoundAsset sound, bool useClipDefaults)
        {
            var src = _go.AddComponent<NeziaAudioSource>();
            src.playOnAwake = false;
            src.useClipDefaults = useClipDefaults;
            src.sound = sound;
            src.volume = 0.05f;
            return src;
        }

        internal static IEnumerator WaitUntil(Func<bool> done, float timeoutSeconds)
        {
            float end = Time.realtimeSinceStartup + timeoutSeconds;
            while (!done() && Time.realtimeSinceStartup < end) yield return null;
        }

        // 48 kHz / モノラル / 16-bit の 440 Hz サイン波 WAV。
        internal static byte[] SineWav(float seconds)
        {
            const int rate = 48000;
            int frames = (int)(rate * seconds);
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            w.Write(new[] { 'R', 'I', 'F', 'F' });
            w.Write(36 + frames * 2);
            w.Write(new[] { 'W', 'A', 'V', 'E', 'f', 'm', 't', ' ' });
            w.Write(16);
            w.Write((short)1); // PCM
            w.Write((short)1); // mono
            w.Write(rate);
            w.Write(rate * 2);
            w.Write((short)2);
            w.Write((short)16);
            w.Write(new[] { 'd', 'a', 't', 'a' });
            w.Write(frames * 2);
            for (int i = 0; i < frames; i++)
                w.Write((short)(Math.Sin(2 * Math.PI * 440 * i / rate) * 8000));
            w.Flush();
            return ms.ToArray();
        }
    }
}
