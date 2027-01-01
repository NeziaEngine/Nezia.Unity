using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Nezia.Unity.Tests
{
    /// <summary>Event と名前での呼び出し (<see cref="NeziaEngine.PostEvent(string, GameObject)"/>) の結合テスト。</summary>
    public sealed class NeziaEventTests
    {
        private readonly List<Object> _created = new();
        private readonly List<(NeziaPlaying playing, uint tag)> _notified = new();
        private NeziaAudioClip _clip;
        private NeziaAudioClip _loop;
        private GameObject _go;

        [SetUp]
        public void SetUp()
        {
            NeziaEngine.Initialize();
            _clip = Clip("test/short", loop: false);
            _loop = Clip("test/loop", loop: true);
            _go = Own(new GameObject("NeziaEventTests"));
            _notified.Clear();
            NeziaEngine.UserNotified += OnNotified;
        }

        [TearDown]
        public void TearDown()
        {
            NeziaEngine.UserNotified -= OnNotified;
            NeziaEngine.StopAll();
            for (int i = _created.Count - 1; i >= 0; i--)
                if (_created[i] != null) Object.DestroyImmediate(_created[i]);
            _created.Clear();
        }

        private void OnNotified(NeziaPlaying p, uint tag) => _notified.Add((p, tag));

        [UnityTest]
        public IEnumerator SoundName_PlaysAndEnds()
        {
            var p = NeziaEngine.PostEvent("TEST/Short", _go);
            Assert.IsTrue(p.IsPlaying);
            yield return Ends(p);
            // 2 回目は登録済み (core の辞書から引く)。
            p = NeziaEngine.PostEvent(NeziaLogicalId.FromName("test/short"));
            Assert.IsTrue(p.IsPlaying);
            yield return Ends(p);
        }

        [UnityTest]
        public IEnumerator LoopedSoundName_KeepsPlayingUntilStopped()
        {
            var p = NeziaEngine.PostEvent("test/loop", _go);
            yield return new WaitForSecondsRealtime(0.3f);
            Assert.IsTrue(p.IsPlaying, "名前で呼んだループ音が鳴り続けていない");
            p.Stop();
            yield return Ends(p);
        }

        [UnityTest]
        public IEnumerator EventName_RunsActionsAndNotifies()
        {
            Event("Test_Play",
                new NeziaEventAction { type = NeziaEventActionType.Play, sound = _clip },
                new NeziaEventAction { type = NeziaEventActionType.Notify, tag = 42, delay = 0.05f });
            var p = NeziaEngine.PostEvent("test_play", _go);
            Assert.IsTrue(p.IsPlaying);
            yield return Ends(p);
            CollectionAssert.AreEqual(new[] { (p, 42u) }, _notified);
        }

        [UnityTest]
        public IEnumerator StopAction_StopsOnlyTheSameGameObject()
        {
            var other = Own(new GameObject("other"));
            var play = Event("play", new NeziaEventAction { type = NeziaEventActionType.Play, sound = _loop });
            var stop = Event("stop", new NeziaEventAction { type = NeziaEventActionType.Stop, sound = _loop });
            var a = NeziaEngine.PostEvent(play, _go);
            var b = NeziaEngine.PostEvent(play, other);
            yield return new WaitForSecondsRealtime(0.1f);
            NeziaEngine.PostEvent(stop, _go);
            yield return Ends(a);
            Assert.IsTrue(b.IsPlaying, "別の GameObject の音まで止まった");
            b.Stop();
        }

        [UnityTest]
        public IEnumerator DisablingTheGameObject_StopsItsSounds_AndItCanPlayAgain()
        {
            var p = NeziaEngine.PostEvent("test/loop", _go);
            yield return new WaitForSecondsRealtime(0.1f);
            Assert.IsTrue(p.IsPlaying);
            _go.SetActive(false);
            yield return Ends(p);

            LogAssert.Expect(LogType.Warning, new Regex("無効な GameObject"));
            Assert.IsFalse(NeziaEngine.PostEvent("test/loop", _go).IsValid);

            _go.SetActive(true);
            p = NeziaEngine.PostEvent("test/loop", _go);
            yield return new WaitForSecondsRealtime(0.1f);
            Assert.IsTrue(p.IsPlaying);
            p.Stop();
            yield return Ends(p);
        }

        [UnityTest]
        public IEnumerator UnknownName_WarnsAndEnds()
        {
            LogAssert.Expect(LogType.Warning, new Regex("'no/such/name'"));
            var p = NeziaEngine.PostEvent("no/such/name", _go);
            Assert.IsTrue(p.IsValid);
            yield return Ends(p);
        }

        [UnityTest]
        public IEnumerator ChangingASound_ReRegistersEventsThatUseIt()
        {
            var play = Event("Test_Loop", new NeziaEventAction { type = NeziaEventActionType.Play, sound = _loop });
            var nested = Event("Test_Nested", new NeziaEventAction { type = NeziaEventActionType.PostEvent, eventAsset = play });
            var p = NeziaEngine.PostEvent("Test_Nested", _go);
            yield return new WaitForSecondsRealtime(0.1f);
            Assert.IsTrue(p.IsPlaying);
            p.Stop();

            _loop.LogicalName = "test/renamed"; // 登録し直し = ネイティブの ID が変わる
            foreach (var name in new[] { "Test_Nested", "Test_Loop", "test/renamed" })
            {
                p = NeziaEngine.PostEvent(name, _go);
                yield return new WaitForSecondsRealtime(0.1f);
                Assert.IsTrue(p.IsPlaying, name);
                p.Stop();
            }
            Assert.IsNotNull(nested);

            LogAssert.Expect(LogType.Warning, new Regex("'test/loop'"));
            p = NeziaEngine.PostEvent("test/loop");
            yield return Ends(p);
        }

        [UnityTest]
        public IEnumerator DuplicateName_WarnsOnceWhenUsed()
        {
            Clip("test/short", loop: false);
            LogAssert.Expect(LogType.Warning, new Regex("複数のアセット"));
            var p = NeziaEngine.PostEvent("test/short");
            yield return Ends(p);
            p = NeziaEngine.PostEvent("test/short");
            yield return Ends(p);
            LogAssert.NoUnexpectedReceived();
        }

        [UnityTest]
        public IEnumerator RecursiveEvent_IsReportedWithoutHanging()
        {
            var a = Event("a");
            var b = Event("b", new NeziaEventAction { type = NeziaEventActionType.PostEvent, eventAsset = a });
            a.SetActions(new[] { new NeziaEventAction { type = NeziaEventActionType.PostEvent, eventAsset = b } });
            LogAssert.Expect(LogType.Warning, new Regex("自分自身"));
            LogAssert.Expect(LogType.Warning, new Regex("b: アクション 0"));
            var p = NeziaEngine.PostEvent(a);
            Assert.IsTrue(p.IsValid);
            yield return Ends(p);
        }

        [UnityTest]
        public IEnumerator SnapshotAction_SharesOneNativeSnapshot()
        {
            var mixer = Own(ScriptableObject.CreateInstance<NeziaMixerAsset>());
            var snapshot = Own(ScriptableObject.CreateInstance<NeziaSnapshotAsset>());
            typeof(NeziaSnapshotAsset).GetField("mixer", BindingFlags.NonPublic | BindingFlags.Instance)
                .SetValue(snapshot, mixer);
            var action = new NeziaEventAction { type = NeziaEventActionType.ApplySnapshot, snapshot = snapshot, fade = 0.05f };
            var p = NeziaEngine.PostEvent(Event("snap1", action));
            Assert.IsTrue(snapshot.TryGetNative(out var first));
            yield return Ends(p);
            yield return Ends(NeziaEngine.PostEvent(Event("snap2", action)));
            Assert.IsTrue(snapshot.TryGetNative(out var second));
            Assert.AreEqual(first, second);
            LogAssert.NoUnexpectedReceived();
        }

        // ビルドではエンジンの作り直しに対応していない (NeziaEngine.Shutdown の説明を参照)。
        [UnityTest]
        [UnityPlatform(RuntimePlatform.OSXEditor, RuntimePlatform.WindowsEditor, RuntimePlatform.LinuxEditor)]
        public IEnumerator NamesAndEmitters_SurviveEngineRestart()
        {
            var play = Event("Test_Play", new NeziaEventAction { type = NeziaEventActionType.Play, sound = _loop });
            NeziaEngine.PostEvent("Test_Play", _go);
            yield return null;
            NeziaEngine.Shutdown();
            NeziaEngine.Initialize();
            foreach (var p in new[] { NeziaEngine.PostEvent("Test_Play", _go), NeziaEngine.PostEvent(play, _go) })
            {
                yield return new WaitForSecondsRealtime(0.1f);
                Assert.IsTrue(p.IsPlaying);
                p.Stop();
                yield return Ends(p);
            }
        }

        [UnityTest]
        public IEnumerator RepeatedPostByName_DoesNotAllocate()
        {
            for (int i = 0; i < 4; i++) NeziaEngine.PostEvent("test/short", _go);
            yield return new WaitForSecondsRealtime(0.3f);
            var id = NeziaLogicalId.FromName("test/short");
            var recorder = Recorder.Get("GC.Alloc");
            recorder.FilterToCurrentThread();
            recorder.enabled = false; // 直前までの計測を捨てる
            recorder.enabled = true;
            NeziaEngine.PostEvent("test/short", _go);
            var p = NeziaEngine.PostEvent(id, _go);
            recorder.enabled = false;
            int allocations = recorder.sampleBlockCount;
            recorder.CollectFromAllThreads();
            yield return Ends(p);
            Assert.AreEqual(0, allocations);
        }

        private T Own<T>(T o) where T : Object
        {
            _created.Add(o);
            return o;
        }

        private NeziaAudioClip Clip(string logicalName, bool loop)
        {
            var c = Own(NeziaAudioClip.CreateFromBytes(NeziaPlaybackTests.SineWav(0.05f)));
            JsonUtility.FromJsonOverwrite($"{{\"_volume\":0.05,\"_loop\":{(loop ? "true" : "false")}}}", c);
            c.name = logicalName;
            c.LogicalName = logicalName;
            return c;
        }

        private NeziaEventAsset Event(string logicalName, params NeziaEventAction[] actions)
        {
            var e = Own(ScriptableObject.CreateInstance<NeziaEventAsset>());
            e.name = logicalName;
            e.LogicalName = logicalName;
            e.SetActions(actions);
            return e;
        }

        private static IEnumerator Ends(NeziaPlaying p)
        {
            yield return NeziaPlaybackTests.WaitUntil(() => !p.IsPlaying, 2f);
            Assert.IsFalse(p.IsPlaying, "終わらない");
            yield return null; // 終了の通知の振り分けまで待つ
        }
    }
}
