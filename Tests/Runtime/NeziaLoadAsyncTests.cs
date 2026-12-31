using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Unity.Collections;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Nezia.Unity.Tests
{
    /// <summary>非同期ロード (<see cref="NeziaSoundAsset.LoadAsync"/> など) の結合テスト。</summary>
    public sealed class NeziaLoadAsyncTests
    {
        private readonly List<Object> _created = new();

        [SetUp]
        public void SetUp()
        {
            NeziaEngine.Shutdown();
            NeziaEngine.Initialize();
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var o in _created) if (o != null) Object.DestroyImmediate(o);
            _created.Clear();
            NeziaEngine.Shutdown();
            NeziaEngine.Initialize();
        }

        public enum Source { RuntimeBytes, Compressed, Uncompressed }

        [UnityTest]
        public IEnumerator Clip_LoadsWithoutBlocking_AndMatchesTheBlockingLoad([Values] Source source)
        {
            var expected = NewClip(source, 1f);
            ulong before = BufferBytes;
            Assert.IsTrue(expected.GetOrLoadBuffer().IsValid);
            ulong size = BufferBytes - before;

            var clip = NewClip(source, 1f);
            before = BufferBytes;
            var load = Watch(clip.LoadAsync());
            Assert.IsFalse(load.IsDone, "その場で読んでしまっている");
            yield return Until(load);
            Assert.IsTrue(load.Result);
            Assert.AreEqual(size, BufferBytes - before, 256.0, "同期ロードと違う持ち方をしている");
            Assert.IsTrue(clip.TryGetLoadedBufferIndex(out _));

            Assert.IsTrue(Watch(clip.LoadAsync()).Result, "読み終わっていれば、その場で終わる");
            LogAssert.NoUnexpectedReceived();
        }

        /// <summary>
        /// 渡した <c>byte[]</c> は、ビルドでは読み込んだ後に手放す。Editor ではプレイのたびに読み直すので残す。
        /// </summary>
        [UnityTest]
        public IEnumerator RuntimeBytes_AreReleasedAfterLoading([Values] bool async)
        {
            var clip = NewClip(Source.RuntimeBytes, 0.1f);
            int size = clip.Encoded.Length;
            Assert.Greater(size, 0);
            if (async)
            {
                var load = Watch(clip.LoadAsync());
                Assert.AreEqual(size, clip.Encoded.Length, "読み終わる前に手放している");
                yield return Until(load);
                Assert.IsTrue(load.Result);
            }
            else Assert.IsTrue(clip.GetOrLoadBuffer().IsValid);
            Assert.AreEqual(Application.isEditor ? size : 0, clip.Encoded.Length);

            // 手放した後も、読み直さずに鳴らせる。
            var src = New<GameObject>().AddComponent<NeziaAudioSource>();
            src.sound = clip;
            src.Play();
            Assert.IsTrue(src.isPlaying);
            LogAssert.NoUnexpectedReceived();
        }

        /// <summary>C# のヒープの外にあるデータから、すぐ鳴らせるクリップを作る。読んだ後は元のデータを使わない。</summary>
        [UnityTest]
        public IEnumerator NativeData_BecomesAPlayableClip()
        {
            var wav = NeziaPlaybackTests.SineWav(0.5f);
            ulong before = BufferBytes;
            Assert.IsTrue(NewClip(Source.RuntimeBytes, 0.5f).GetOrLoadBuffer().IsValid);
            ulong size = BufferBytes - before;

            before = BufferBytes;
            var data = new NativeArray<byte>(wav, Allocator.Persistent);
            var load = Watch(NeziaAudioClip.LoadFromBytesAsync(data.AsReadOnly()));
            Assert.IsFalse(load.IsDone, "その場で読んでしまっている");
            yield return Until(load);
            data.Dispose();
            Assert.IsNull(load.Error);
            var clip = load.Result;
            _created.Add(clip);
            Assert.AreEqual(size, BufferBytes - before, 256.0, "byte[] から読んだときと違う持ち方をしている");
            Assert.AreEqual(Application.isEditor ? wav.Length : 0, clip.Encoded.Length);

            var src = New<GameObject>().AddComponent<NeziaAudioSource>();
            src.sound = clip;
            src.Play();
            Assert.IsTrue(src.isPlaying);
            src.Stop();
            Object.DestroyImmediate(clip);
            yield return null;
            Assert.Less(BufferBytes, before + 4096, "破棄しても音声データが残っている");
            LogAssert.NoUnexpectedReceived();
        }

        [UnityTest]
        public IEnumerator NativeData_BrokenOrCancelled()
        {
            Assert.Throws<ArgumentException>(() => NeziaAudioClip.LoadFromBytesAsync(default));
            var broken = new NativeArray<byte>(new byte[] { 1, 2, 3, 4 }, Allocator.Persistent);
            var load = Watch(NeziaAudioClip.LoadFromBytesAsync(broken.AsReadOnly()));
            yield return Until(load);
            broken.Dispose();
            Assert.IsNull(load.Error);
            Assert.IsTrue(load.Result == null);

            var data = new NativeArray<byte>(NeziaPlaybackTests.SineWav(30f), Allocator.Persistent);
            load = Watch(NeziaAudioClip.LoadFromBytesAsync(data.AsReadOnly()));
            NeziaEngine.Shutdown();
            data.Dispose();
            Assert.IsInstanceOf<OperationCanceledException>(load.Error);
            NeziaEngine.Initialize();
        }

#if UNITY_EDITOR
        /// <summary>読み終わりを受け取る前に解放したら、Editor で知らせる。</summary>
        [UnityTest]
        public IEnumerator NativeData_DisposedTooEarly_IsReported()
        {
            var data = new NativeArray<byte>(NeziaPlaybackTests.SineWav(0.01f), Allocator.Persistent);
            var load = Watch(NeziaBuffer.LoadFromBytesAsync(data.AsReadOnly()));
            System.Threading.Thread.Sleep(300); // ロード用スレッドは読み終わっている (解放済みのメモリは読ませない)
            data.Dispose();
            LogAssert.Expect(LogType.Error, new Regex("読み終わる前に解放"));
            yield return Until(load);
            Assert.IsTrue(load.Result.IsValid);
            load.Result.Unload();
        }
#endif

        [UnityTest]
        public IEnumerator Event_LoadsEveryClipItUses()
        {
            var a = NewClip(Source.RuntimeBytes, 0.1f);
            var b = NewClip(Source.Compressed, 0.1f);
            var c = NewClip(Source.Uncompressed, 0.1f);
            var random = New<NeziaRandomContainer>();
            random.children = new NeziaSoundAsset[] { a, null, b, a };
            var inner = NewEvent(new NeziaEventAction { type = NeziaEventActionType.Play, sound = c });
            var e = NewEvent(
                new NeziaEventAction { type = NeziaEventActionType.Play, sound = random },
                new NeziaEventAction { type = NeziaEventActionType.Stop },
                new NeziaEventAction { type = NeziaEventActionType.PostEvent, eventAsset = inner });

            // 同時に何度頼んでも、読むのは 1 回。
            var first = Watch(e.LoadAsync());
            var second = Watch(random.LoadAsync());
            yield return Until(first);
            yield return Until(second);
            Assert.IsTrue(first.Result && second.Result);
            foreach (var clip in new[] { a, b, c }) Assert.IsTrue(clip.TryGetLoadedBufferIndex(out _));
            ulong bytes = BufferBytes;
            Assert.IsTrue(NeziaEngine.PostEvent(e).IsValid);
            Assert.AreEqual(bytes, BufferBytes, "鳴らしたときに読み直している");
            LogAssert.NoUnexpectedReceived();
        }

        /// <summary>自分自身を含む Container でも止まらない。</summary>
        [UnityTest]
        public IEnumerator SelfContainingContainer_Finishes()
        {
            var random = New<NeziaRandomContainer>();
            random.children = new NeziaSoundAsset[] { NewClip(Source.RuntimeBytes, 0.1f), random };
            LogAssert.ignoreFailingMessages = true;
            var load = Watch(random.LoadAsync());
            yield return Until(load);
            LogAssert.ignoreFailingMessages = false;
        }

        /// <summary>ロード中に鳴らすと、前の長いロードを飛ばして読み、必ず鳴る。</summary>
        [UnityTest]
        public IEnumerator PlayingWhileLoading_WaitsAndPlays()
        {
            var longClip = NewClip(Source.RuntimeBytes, 60f);
            var clip = NewClip(Source.RuntimeBytes, 0.5f);
            var first = Watch(longClip.LoadAsync());
            var load = Watch(clip.LoadAsync());
            var src = New<GameObject>().AddComponent<NeziaAudioSource>();
            src.sound = clip;
            LogAssert.Expect(LogType.Warning, new Regex("LoadAsync が終わる前に"));
            src.Play();
            Assert.IsTrue(src.isPlaying);
            Assert.IsFalse(longClip.TryGetLoadedBufferIndex(out _), "前のロードまで待っている");
            Assert.IsFalse(load.IsDone, "LoadAsync の再開はフレームの末尾");
            yield return Until(load);
            Assert.IsTrue(load.Result);
            yield return Until(first);
            Assert.IsTrue(first.Result);
            LogAssert.NoUnexpectedReceived();
        }

        /// <summary>ロードの完了を受けたコードが、同じフレームに終わったほかの音をすぐ鳴らせる。</summary>
        [UnityTest]
        public IEnumerator PlayingAnotherClip_FromACompletion_Works()
        {
            var clips = new NeziaAudioClip[20];
            for (int i = 0; i < clips.Length; i++) clips[i] = NewClip(Source.RuntimeBytes, 0.01f);
            int played = 0;
            var loads = new List<Watched<bool>>();
            foreach (var clip in clips) loads.Add(Watch(PlayLast(clip)));
            // 1 回の取り出しに、全部の結果をまとめて入れる。
            System.Threading.Thread.Sleep(300);
            foreach (var load in loads) yield return Until(load);
            Assert.AreEqual(clips.Length, played);
            LogAssert.NoUnexpectedReceived();

            async Awaitable<bool> PlayLast(NeziaAudioClip clip)
            {
                await clip.LoadAsync();
                if (clips[^1].GetOrLoadBuffer().IsValid) played++;
                return true;
            }
        }

        [UnityTest]
        public IEnumerator BrokenData_ReturnsFalse()
        {
            var clip = NeziaAudioClip.CreateFromBytes(new byte[] { 1, 2, 3, 4 });
            _created.Add(clip);
            LogAssert.ignoreFailingMessages = true;
            var load = Watch(clip.LoadAsync());
            yield return Until(load);
            LogAssert.ignoreFailingMessages = false;
            Assert.IsFalse(load.Result);

            var bytes = Watch(NeziaBuffer.LoadFromBytesAsync(new byte[] { 1, 2, 3, 4 }));
            yield return Until(bytes);
            Assert.IsFalse(bytes.Result.IsValid);
        }

        /// <summary>途中で破棄しても、データを読み続けて落ちたり、バッファが残ったりしない。</summary>
        [UnityTest]
        public IEnumerator DestroyingWhileLoading_CancelsAndLeavesNothing([Values] Source source)
        {
            ulong before = BufferBytes;
            var loads = new List<Watched<bool>>();
            for (int i = 0; i < 20; i++)
            {
                var clip = NewClip(source, 1f);
                loads.Add(Watch(clip.LoadAsync()));
                if (i % 2 == 0) yield return null;
                if (clip.TryGetLoadedBufferIndex(out _)) { loads.RemoveAt(loads.Count - 1); }
                var data = clip.encodedData;
                Object.DestroyImmediate(clip);
                if (data != null) Object.DestroyImmediate(data);
            }
            foreach (var load in loads)
            {
                yield return Until(load);
                Assert.IsInstanceOf<OperationCanceledException>(load.Error);
            }
            yield return null;
            Assert.Less(BufferBytes, before + 4096, "音声データが残っている");
            LogAssert.NoUnexpectedReceived();
        }

        [UnityTest]
        public IEnumerator Shutdown_CancelsLoads_AndTheClipLoadsAgain()
        {
            var clips = new[]
            {
                NewClip(Source.RuntimeBytes, 30f), NewClip(Source.Uncompressed, 1f), NewClip(Source.Compressed, 1f),
            };
            var loads = Array.ConvertAll(clips, c => Watch(c.LoadAsync()));
            NeziaEngine.Shutdown();
            foreach (var load in loads) Assert.IsInstanceOf<OperationCanceledException>(load.Error);
            NeziaEngine.Initialize();
            foreach (var clip in clips)
            {
                var again = Watch(clip.LoadAsync());
                yield return Until(again);
                Assert.IsTrue(again.Result);
            }
            LogAssert.NoUnexpectedReceived();
        }

        [UnityTest]
        public IEnumerator Buffers_LoadFromBytesFilesAndAudioClips()
        {
            var wav = NeziaPlaybackTests.SineWav(0.1f);
            var path = Path.Combine(Application.temporaryCachePath, "nezia-load-async.wav");
            File.WriteAllBytes(path, wav);
            Assert.AreEqual(4800, Frames(NeziaBuffer.LoadFromAudioClip(NewAudioClip())), "同期版");
            var loads = new[]
            {
                Watch(NeziaBuffer.LoadFromBytesAsync(wav)),
                Watch(NeziaBuffer.LoadFromFileAsync(path)),
                Watch(NeziaBuffer.LoadFromAudioClipAsync(NewAudioClip())),
            };
            foreach (var load in loads)
            {
                yield return Until(load);
                Assert.IsNull(load.Error);
                Assert.AreEqual(4800, Frames(load.Result));
                load.Result.Unload();
            }
            File.Delete(path);

            AudioClip NewAudioClip()
            {
                var audio = AudioClip.Create("sine", 4800, 1, 48000, false);
                _created.Add(audio);
                audio.SetData(new float[4800], 0);
                return audio;
            }

            static int Frames(NeziaBuffer buffer)
            {
                using var reader = buffer.OpenReader();
                return (int)reader.TotalFrames;
            }
        }

        /// <summary>多くの音をまとめて頼んでも、1 フレームに集中しない。</summary>
        [UnityTest]
        public IEnumerator ManyCompressedClips_AreSpreadOverFrames()
        {
            const int count = 2000;
            var data = NeziaPlaybackTests.EncodeAdpcm(NeziaPlaybackTests.SineWav(1f), 2);
            var random = New<NeziaRandomContainer>();
            random.children = new NeziaSoundAsset[count];
            for (int i = 0; i < count; i++) random.children[i] = Imported(data);
            var load = Watch(NeziaLoad.WhenAll(NeziaLoad.Begin(new List<NeziaAudioClip>(
                Array.ConvertAll(random.children, c => (NeziaAudioClip)c)))));
            double longest = 0;
            int frames = 0;
            while (!load.IsDone && frames < 5000)
            {
                long start = System.Diagnostics.Stopwatch.GetTimestamp();
                NeziaLoad.UpdateQueue();
                double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0
                            / System.Diagnostics.Stopwatch.Frequency;
                longest = Math.Max(longest, ms);
                frames++;
            }
            Debug.Log($"[NeziaLoadAsyncTests] {count} 件: {frames} 回, 最長 {longest:F2} ms");
            Assert.IsTrue(load.Result);
            Assert.Greater(frames, 1);
            yield break;
        }

        // ─── 補助 ────────────────────────────────────────────────

        private static ulong BufferBytes => NeziaEngine.GetMemoryStats().BuffersBytes;

        private T New<T>() where T : Object
        {
            Object o = typeof(T) == typeof(GameObject) ? new GameObject() : ScriptableObject.CreateInstance(typeof(T));
            _created.Add(o);
            return (T)o;
        }

        private NeziaEventAsset NewEvent(params NeziaEventAction[] actions)
        {
            var e = New<NeziaEventAsset>();
            e.SetActions(actions);
            return e;
        }

        private NeziaAudioClip NewClip(Source source, float seconds)
        {
            var wav = NeziaPlaybackTests.SineWav(seconds);
            if (source != Source.RuntimeBytes)
                return Imported(source == Source.Compressed ? NeziaPlaybackTests.EncodeAdpcm(wav, 2) : wav);
            var clip = NeziaAudioClip.CreateFromBytes(wav);
            _created.Add(clip);
            return clip;
        }

        private NeziaAudioClip Imported(byte[] data)
        {
            var clip = New<NeziaAudioClip>();
            clip.encodedData = new TextAsset(new ReadOnlySpan<byte>(data));
            _created.Add(clip.encodedData);
            return clip;
        }

        private sealed class Watched<T>
        {
            internal bool IsDone;
            internal T Result;
            internal Exception Error;
        }

        private static Watched<T> Watch<T>(Awaitable<T> awaitable)
        {
            var w = new Watched<T>();
            Run();
            return w;

            async void Run()
            {
                try { w.Result = await awaitable; }
                catch (Exception e) { w.Error = e; }
                w.IsDone = true;
            }
        }

        private static IEnumerator Until<T>(Watched<T> w)
        {
            float end = Time.realtimeSinceStartup + 20f;
            while (!w.IsDone && Time.realtimeSinceStartup < end) yield return null;
            Assert.IsTrue(w.IsDone, "終わらない");
        }
    }
}
