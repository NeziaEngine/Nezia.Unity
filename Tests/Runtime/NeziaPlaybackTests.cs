using System;
using System.Collections;
using System.IO;
using Nezia.Native;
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

        /// <summary>
        /// import した圧縮済みの音は、import で選んだ層をすべて読み込む。層を省くと、
        /// 「高音質」を選んでも一番粗い層だけで鳴る。
        /// </summary>
        [TestCase(0u)]
        [TestCase(1u)]
        [TestCase(2u)]
        public void ImportedClip_LoadsEveryLayer(uint maxLayer)
        {
            var clip = ScriptableObject.CreateInstance<NeziaAudioClip>();
            clip.encodedData = NewData(EncodeAdpcm(SineWav(1f), maxLayer));
            int encoded = clip.Encoded.Length; // ビルドでは、読み込むと空になる
            try
            {
                ulong before = NeziaEngine.GetMemoryStats().BuffersBytes;
                Assert.IsTrue(clip.GetOrLoadBuffer().IsValid);
                ulong loaded = NeziaEngine.GetMemoryStats().BuffersBytes - before;
                const int header = 32; // NZAD のヘッダー
                Assert.GreaterOrEqual(loaded, (ulong)(encoded - header), "読み込んでいない層がある");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(clip);
            }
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

        [UnityTest]
        public IEnumerator ChangingValues_RightAfterTheEnd_DoesNothing()
        {
            // ネイティブで終わってから、終了の通知を受け取る (フレーム末尾) までの間に操作する。
            var src = NewSource(_clip, useClipDefaults: true);
            src.Play();
            yield return null;
            WaitForNativeEnd(src);
            Assert.IsTrue(src.isPlaying, "まだ通知を受け取っていない");

            src.pitch = 1.5f;
            src.volume = 0.1f;
            src.mute = true;
            src.loop = true;
            src.priority = 10;
            src.dopplerLevel = 0f;
            src.time = 0f;
            src.SetAttenuationCurve(NeziaAttenuationCurve.Invalid);
            src.AddEffect(NeziaEffectKind.LowPass).AsLowPass().Cutoff = 500f;
            src.Pause();
            src.UnPause();

            yield return WaitUntil(() => !src.isPlaying, 2f);
            Assert.IsFalse(src.isPlaying);
            Assert.AreEqual(1.5f, src.pitch, "値は次の再生のために残る");
            src.Play();
            Assert.IsTrue(src.isPlaying);
            src.Stop();
        }

        [UnityTest]
        public IEnumerator StopMany_WithAnEndedSource_StopsTheRest()
        {
            var ended = NewSource(_clip, useClipDefaults: true);
            var looping = NewSource(_clip, useClipDefaults: true);
            looping.loop = true;
            ended.Play();
            looping.Play();
            yield return null;
            WaitForNativeEnd(ended);

            Assert.AreEqual(1, NeziaAudioSource.StopMany(new[] { ended, looping }));
            Assert.IsFalse(ended.isPlaying);
            Assert.IsFalse(looping.isPlaying);
        }

        /// <summary>フレームを進めずに、ネイティブで再生が終わるまで待つ。</summary>
        private static void WaitForNativeEnd(NeziaAudioSource src)
        {
            var playing = new NeziaPlaying(src.PlayingId);
            var end = Time.realtimeSinceStartup + 2f;
            while (playing.IsPlaying && Time.realtimeSinceStartup < end) System.Threading.Thread.Sleep(1);
            Assert.IsFalse(playing.IsPlaying, "ネイティブで終わらない");
        }

        [UnityTest]
        public IEnumerator CompressedClip_PlaysAndFinishes()
        {
            var clip = NeziaAudioClip.CreateFromBytes(SilentNzad(blocks: 75)); // 0.1 秒
            try
            {
                Assert.AreEqual(3, clip.CompressedLayers);
                Assert.AreEqual(0, _clip.CompressedLayers);
                var src = NewSource(clip, useClipDefaults: true);
                src.Play();
                Assert.IsTrue(src.isPlaying);
                yield return WaitUntil(() => !src.isPlaying, 2f);
                Assert.IsFalse(src.isPlaying, "圧縮したクリップも自然終了する");
            }
            finally
            {
                UnityEngine.Object.Destroy(clip);
            }
        }

        [UnityTest]
        public IEnumerator UncompressedImport_StaysPcm16()
        {
            // 実行時に作ったクリップは圧縮して持ち、「圧縮しない」で import したクリップは 16bit のまま持つ。
            var imported = ScriptableObject.CreateInstance<NeziaAudioClip>();
            imported.encodedData = NewData(SineWav(0.05f));
            var wasEnabled = NeziaProfiler.Enabled;
            NeziaProfiler.Enabled = true;
            try
            {
                foreach (var (clip, compressed) in new[] { (_clip, true), (imported, false) })
                {
                    var src = NewSource(clip, useClipDefaults: true);
                    src.loop = true;
                    src.Play();
                    Assert.IsTrue(clip.TryGetLoadedBufferIndex(out var buffer));
                    var rows = new NeziaProfiler.SourceInfo[64];
                    var row = -1;
                    yield return WaitUntil(() => (row = Array.FindIndex(
                        rows, 0, NeziaProfiler.ReadSources(rows), r => r.BufferIndex == buffer)) >= 0, 2f);
                    Assert.GreaterOrEqual(row, 0, "プロファイラに出ない");
                    Assert.AreEqual(compressed, rows[row].LayerMid >= 0f);
                    src.Stop();
                }
            }
            finally
            {
                NeziaProfiler.Enabled = wasEnabled;
                UnityEngine.Object.Destroy(imported);
            }
        }

        /// <summary>import した音のデータの代わり。本物のアセットは <see cref="NeziaImportedClipTests"/> で確かめる。</summary>
        internal static TextAsset NewData(byte[] bytes)
        {
            var data = new TextAsset(new ReadOnlySpan<byte>(bytes));
            NeziaAudioClip.TestOnlyData.Add(data);
            return data;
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

        // 圧縮形式 (NZAD) の 48 kHz / モノラル / 全層の無音。1 ブロックは 64 フレーム・60 バイト。
        private static byte[] SilentNzad(int blocks)
        {
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            w.Write(new[] { 'N', 'Z', 'A', 'D' });
            w.Write((short)1); // 版
            w.Write((short)1); // チャンネル
            w.Write(48000);
            w.Write((short)3); // 層
            w.Write((short)0);
            w.Write((long)blocks * 64);
            w.Write(0L);
            w.Write(new byte[blocks * 60]);
            w.Flush();
            return ms.ToArray();
        }

        internal static unsafe byte[] EncodeAdpcm(byte[] wav, uint maxLayer)
        {
            NeziaBytes encoded;
            fixed (byte* p = wav)
                Assert.AreEqual(NeziaResult.Ok, LibNezia.nezia_audio_encode_adpcm(p, (nuint)wav.Length, maxLayer, &encoded));
            try { return new ReadOnlySpan<byte>(encoded.ptr, (int)encoded.len).ToArray(); }
            finally { LibNezia.nezia_bytes_free(encoded); }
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
