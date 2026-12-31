using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Nezia.Unity.Tests
{
    /// <summary>
    /// Switch / Sequence Container の結合テスト。どの子が鳴ったかは、終わる (短い Clip) か
    /// 鳴り続ける (ループする Clip) かで見分ける。
    /// </summary>
    public sealed class NeziaContainerTests
    {
        private readonly List<Object> _created = new();
        private NeziaAudioClip _short;
        private NeziaAudioClip _loop;
        private NeziaSwitchGroup _group;
        private NeziaSwitchContainer _switch; // Off = 短い音、On = ループ
        private GameObject _go;

        [SetUp]
        public void SetUp()
        {
            NeziaEngine.Initialize();
            _short = Clip(0.05f, loop: false);
            _loop = Clip(0.05f, loop: true);
            _group = Group("Off", "On");
            _switch = Switch(_group, null, ("Off", _short), ("On", _loop));
            _go = Own(new GameObject("NeziaContainerTests"));
        }

        [TearDown]
        public void TearDown()
        {
            NeziaEngine.StopAll();
            for (int i = _created.Count - 1; i >= 0; i--)
                if (_created[i] != null) Object.DestroyImmediate(_created[i]);
            _created.Clear();
        }

        // ─── Switch ──────────────────────────────────────────────

        [UnityTest]
        public IEnumerator Switch_GameObjectValueWinsOverTheGlobalValue()
        {
            var other = Own(new GameObject("other"));
            yield return Plays(_switch, _go, loops: false); // 一番上が初期値
            Assert.IsTrue(NeziaEngine.SetSwitch(_group, "on")); // 大文字小文字は区別しない
            yield return Plays(_switch, _go, loops: true);
            Assert.IsTrue(NeziaEngine.SetSwitch(_group, "Off", _go));
            yield return Plays(_switch, _go, loops: false);
            yield return Plays(_switch, other, loops: true);
            NeziaEngine.ClearSwitch(_group, _go);
            yield return Plays(_switch, _go, loops: true);
        }

        [UnityTest]
        public IEnumerator Switch_GameObjectValueSurvivesDisable()
        {
            NeziaEngine.SetSwitch(_group, "On", _go);
            yield return Plays(_switch, _go, loops: true);
            _go.SetActive(false);
            _go.SetActive(true);
            yield return Plays(_switch, _go, loops: true);
        }

        [UnityTest]
        public IEnumerator Switch_AppliesToAudioSourcesOnTheSameGameObject()
        {
            var src = Source(_switch);
            NeziaEngine.SetSwitch(_group, "On", _go); // エミッターを作る前
            src.Play();
            yield return new WaitForSecondsRealtime(0.3f);
            Assert.IsTrue(src.isPlaying, "再生の前に設定した値が効いていない");
            NeziaEngine.SetSwitch(_group, "Off", _go); // 作った後
            src.Play();
            yield return NeziaPlaybackTests.WaitUntil(() => !src.isPlaying, 2f);
            Assert.IsFalse(src.isPlaying, "再生の後に変えた値が効いていない");
        }

        [UnityTest]
        public IEnumerator Switch_UsesTheDefaultSound_OrStaysSilent()
        {
            NeziaEngine.SetSwitch(_group, "On");
            yield return Plays(Switch(_group, _loop, ("Off", _short)), _go, loops: true);
            yield return Plays(Switch(_group, null, ("Off", _loop)), _go, loops: false);
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Switch_ReportsUnknownValuesAndTooManyOverrides()
        {
            LogAssert.Expect(LogType.Warning, new Regex("'Typo'"));
            Assert.IsFalse(NeziaEngine.SetSwitch(_group, "Typo"));
            for (int i = 0; i < 4; i++) Assert.IsTrue(NeziaEngine.SetSwitch(Group("a", "b"), "b", _go));
            LogAssert.Expect(LogType.Warning, new Regex("4 つまで"));
            Assert.IsFalse(NeziaEngine.SetSwitch(_group, "On", _go));
        }

        [UnityTest]
        public IEnumerator Switch_KeepsItsValueWhenTheListIsReordered()
        {
            NeziaEngine.SetSwitch(_group, "On");
            yield return Plays(_switch, _go, loops: true);
            _group.SetValues(new[] { "On", "New", "Off" });
            yield return Plays(_switch, _go, loops: true);
            NeziaEngine.SetSwitch(_group, "Off");
            yield return Plays(_switch, _go, loops: false);
        }

        // ビルドではエンジンの作り直しに対応していない (NeziaEngine.Shutdown の説明を参照)。
        [UnityTest]
        [UnityPlatform(RuntimePlatform.OSXEditor, RuntimePlatform.WindowsEditor, RuntimePlatform.LinuxEditor)]
        public IEnumerator Switch_WorksAfterEngineRestart()
        {
            NeziaEngine.SetSwitch(_group, "On", _go);
            yield return Plays(_switch, _go, loops: true);
            NeziaEngine.Shutdown();
            NeziaEngine.Initialize();
            yield return Plays(_switch, _go, loops: true);
            yield return Plays(_switch, null, loops: false);
        }

        // ─── Sequence ────────────────────────────────────────────

        [UnityTest]
        public IEnumerator SequenceStep_PlaysTheNextChildEachTime()
        {
            var seq = Sequence();
            seq.SetStep(new NeziaSoundAsset[] { _short, _loop });
            for (int i = 0; i < 2; i++)
            {
                yield return Plays(seq, _go, loops: false);
                yield return Plays(seq, _go, loops: true);
            }
        }

        [UnityTest]
        public IEnumerator SequenceContinuous_PlaysAllChildrenOnce()
        {
            var seq = Sequence();
            seq.SetContinuous(Enumerable.Repeat<NeziaSoundAsset>(Clip(0.2f, false), 3));
            var p = Post(seq, _go);
            yield return new WaitForSecondsRealtime(0.4f); // 1 つ目 (0.2 秒) では終わらない
            Assert.IsTrue(p.IsPlaying);
            yield return Ends(p);
        }

        [UnityTest]
        public IEnumerator SequenceContinuous_IntroThenLoop()
        {
            var seq = Sequence();
            seq.SetContinuous(new NeziaSoundAsset[] { _short, _loop });
            yield return Plays(seq, _go, loops: true);

            var src = Source(seq);
            src.Play();
            yield return new WaitForSecondsRealtime(0.3f);
            Assert.IsTrue(src.isPlaying);
            src.loop = false; // 今の回で抜けて終わる
            yield return NeziaPlaybackTests.WaitUntil(() => !src.isPlaying, 2f);
            Assert.IsFalse(src.isPlaying);
        }

        [UnityTest]
        public IEnumerator SequenceContinuous_CompatibilityLoopRepeatsTheWholeSequence()
        {
            var seq = Sequence();
            seq.SetContinuous(new NeziaSoundAsset[] { _short, _loop }, NeziaSequenceJoin.Crossfade, 0.01f);
            var src = Source(seq);
            src.useClipDefaults = false;
            src.loop = false;
            src.Play();
            yield return NeziaPlaybackTests.WaitUntil(() => !src.isPlaying, 2f);
            Assert.IsFalse(src.isPlaying, "互換モードでは子の Loop を使わない");
            src.loop = true;
            src.Play();
            yield return new WaitForSecondsRealtime(0.4f);
            Assert.IsTrue(src.isPlaying);
        }

        // ─── 入れ子 ──────────────────────────────────────────────

        [UnityTest]
        public IEnumerator Nested_ChildChangesReachTheParent()
        {
            var inner = Sequence();
            inner.SetContinuous(new NeziaSoundAsset[] { _short });
            var outer = Switch(_group, inner);
            yield return Plays(outer, _go, loops: false);
            inner.SetContinuous(new NeziaSoundAsset[] { _short, _loop });
            yield return Plays(outer, _go, loops: true);
        }

        [Test]
        public void Nested_SelfReferenceIsReportedWithoutHanging()
        {
            var a = Sequence();
            var b = Sequence();
            b.SetStep(new NeziaSoundAsset[] { a, _short });
            a.SetStep(new NeziaSoundAsset[] { b });
            LogAssert.Expect(LogType.Warning, new Regex("自分自身"));
            LogAssert.Expect(LogType.Warning, new Regex("0 番目"));
            Assert.IsTrue(Post(a, _go).IsValid);
            Assert.IsFalse(a.IsSpatial);
            Assert.AreSame(_short, a.Representative);
        }

        [UnityTest]
        public IEnumerator Random_PlaysNestedContainers_AndFollowsTheirChanges()
        {
            var inner = Random(_short);
            var outer = Random(inner);
            yield return Plays(outer, _go, loops: false);
            inner.children = new NeziaSoundAsset[] { _switch };
            inner.InvalidateRegistration();
            yield return Plays(outer, _go, loops: false);
            Assert.IsTrue(NeziaEngine.SetSwitch(_group, "On")); // 中の Switch が選ぶ
            yield return Plays(outer, _go, loops: true);
        }

        [Test]
        public void Random_ClipsAndContainersCanBeMixed()
        {
            var r = Random(_short, _switch, null, _short);
            var ended = 0;
            for (int i = 0; i < 20; i++)
            {
                var p = Post(r, _go);
                if (p.IsValid) ended++;
                p.Stop();
            }
            Assert.AreEqual(20, ended);
        }

        [Test]
        public void Random_SelfReferenceIsReportedWithoutHanging()
        {
            var a = Random();
            var b = Random(a);
            a.children = new NeziaSoundAsset[] { b, _short };
            LogAssert.Expect(LogType.Warning, new Regex("自分自身"));
            LogAssert.Expect(LogType.Warning, new Regex("0 番目"));
            LogAssert.Expect(LogType.Warning, new Regex("no valid children"));
            LogAssert.Expect(LogType.Warning, new Regex("登録できませんでした"));
            LogAssert.Expect(LogType.Warning, new Regex("0 番目"));
            Assert.IsTrue(Post(a, _go).IsValid);
            Assert.IsFalse(a.IsSpatial);
            Assert.AreEqual(0, b.SampleRate);
        }

        [Test]
        public void Random_IsSpatialWhenANestedContainerIs()
        {
            var spatial = Random(_short);
            JsonUtility.FromJsonOverwrite("{\"_spatialBlend\":1}", spatial);
            Assert.IsTrue(Random(_short, spatial).IsSpatial);
            // 子の Clip は、この Container の設定で鳴る。
            var clip = Clip(0.05f, false);
            JsonUtility.FromJsonOverwrite("{\"_spatialBlend\":1}", clip);
            Assert.IsFalse(Random(clip).IsSpatial);
        }

        [Test]
        public void Nested_IsSpatialWhenAnyChildIs()
        {
            var spatial = Clip(0.05f, false);
            JsonUtility.FromJsonOverwrite("{\"_spatialBlend\":1}", spatial);
            var seq = Sequence();
            seq.SetStep(new NeziaSoundAsset[] { _short, spatial });
            Assert.IsTrue(Switch(_group, seq).IsSpatial);
            Assert.IsFalse(_switch.IsSpatial);
        }

        // ─── 補助 ────────────────────────────────────────────────

        private IEnumerator Plays(NeziaSoundAsset sound, GameObject go, bool loops)
        {
            var p = Post(sound, go);
            yield return new WaitForSecondsRealtime(0.4f);
            Assert.AreEqual(loops, p.IsPlaying, loops ? "ループする子が鳴っていない" : "終わる子が鳴っていない");
            p.Stop();
            yield return Ends(p);
        }

        private static NeziaPlaying Post(NeziaSoundAsset sound, GameObject go)
            => NeziaEngine.PostEvent(sound.LogicalName, go);

        private static IEnumerator Ends(NeziaPlaying p)
        {
            yield return NeziaPlaybackTests.WaitUntil(() => !p.IsPlaying, 2f);
            Assert.IsFalse(p.IsPlaying, "終わらない");
        }

        private T Own<T>(T o) where T : Object
        {
            _created.Add(o);
            if (o is NeziaSoundAsset s) s.LogicalName = $"container-test/{_created.Count}";
            return o;
        }

        private NeziaAudioClip Clip(float seconds, bool loop)
        {
            var c = NeziaAudioClip.CreateFromBytes(NeziaPlaybackTests.SineWav(seconds));
            JsonUtility.FromJsonOverwrite($"{{\"_volume\":0.05,\"_loop\":{(loop ? "true" : "false")}}}", c);
            return Own(c);
        }

        private NeziaSwitchGroup Group(params string[] values)
        {
            var g = Own(ScriptableObject.CreateInstance<NeziaSwitchGroup>());
            g.SetValues(values);
            return g;
        }

        private NeziaSwitchContainer Switch(
            NeziaSwitchGroup group, NeziaSoundAsset defaultSound, params (string value, NeziaSoundAsset sound)[] cases)
        {
            var c = Own(ScriptableObject.CreateInstance<NeziaSwitchContainer>());
            c.SetCases(group, cases.Select(x => new NeziaSwitchCase { value = x.value, sound = x.sound }), defaultSound);
            return c;
        }

        private NeziaRandomContainer Random(params NeziaSoundAsset[] children)
        {
            var c = Own(ScriptableObject.CreateInstance<NeziaRandomContainer>());
            c.children = children;
            return c;
        }

        private NeziaSequenceContainer Sequence() => Own(ScriptableObject.CreateInstance<NeziaSequenceContainer>());

        private NeziaAudioSource Source(NeziaSoundAsset sound)
        {
            var src = _go.AddComponent<NeziaAudioSource>();
            src.playOnAwake = false;
            src.useClipDefaults = true;
            src.sound = sound;
            return src;
        }
    }
}
