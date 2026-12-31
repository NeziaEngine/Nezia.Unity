#if UNITY_EDITOR
using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Nezia.Unity.Tests
{
    /// <summary>
    /// Play Mode 中に Mixer を編集したときの結合テスト。エンジンのバスが増え続けないことと、
    /// 作ってあるバスに変更が反映されることを確かめる。
    /// </summary>
    public sealed class NeziaMixerLiveEditTests
    {
        private NeziaMixerAsset _mixer;
        private readonly NeziaProfiler.BusInfo[] _infos = new NeziaProfiler.BusInfo[64];

        [SetUp]
        public void SetUp()
        {
            NeziaEngine.Shutdown();
            NeziaEngine.Initialize();
            NeziaProfiler.Enabled = true;
            _mixer = ScriptableObject.CreateInstance<NeziaMixerAsset>();
        }

        [TearDown]
        public void TearDown()
        {
            NeziaProfiler.Enabled = false;
            Object.DestroyImmediate(_mixer);
            NeziaEngine.Shutdown();
            NeziaEngine.Initialize();
        }

        [UnityTest]
        public IEnumerator ValueEdits_KeepTheBus()
        {
            var node = Add("BGM");
            var bus = Resolve("BGM");
            for (int i = 0; i < 100; i++)
            {
                node.gain = 0.25f + i * 0.001f;
                Assert.AreEqual(bus, Resolve("BGM"), $"edit {i}");
            }
            node.gain = 0.5f;
            node.muted = true;
            Resolve("BGM");
            yield return ReadBuses(2);
            Assert.AreEqual(0.5f, Info(bus).Gain, 1e-4f);
            Assert.IsTrue(Info(bus).Muted);
        }

        /// <summary>意図マクロの控えが付いたエフェクトも、値の変更が作り直しなしで反映される。</summary>
        [Test]
        public void EffectWithAMacroMemo_FollowsValueEdits()
        {
            var node = Add("BGM");
            var memo = new NeziaMacroMemo { name = "telephone" };
            var hpf = new NeziaMixerAsset.HighPass { cutoff = 100f, macro = memo };
            var lpf = new NeziaMixerAsset.LowPass { cutoff = 5000f, macro = memo };
            node.effects.Add(hpf);
            node.effects.Add(lpf);
            Resolve("BGM");
            var before = _mixer.ResolveEffects("BGM").ToArray();
            memo.amount = 1f;
            lpf.cutoff = 3000f;
            Resolve("BGM");
            CollectionAssert.AreEqual(before, _mixer.ResolveEffects("BGM"));
            StringAssert.Contains("3000", _mixer.AppliedEffectJson("BGM", 1));
            LogAssert.NoUnexpectedReceived();
        }

        [UnityTest]
        public IEnumerator Rename_KeepsTheBusAndItsChildren()
        {
            var parent = Add("SFX");
            var child = Add("Foot", "SFX");
            var a = Resolve("SFX");
            var b = Resolve("Foot");
            parent.name = child.parent = "Effects";
            Assert.AreEqual(a, Resolve("Effects"));
            Assert.AreEqual(b, Resolve("Foot"));
            Assert.IsFalse(Resolve("SFX").IsValid);
            yield return ReadBuses(3);
            AssertParent(b, a);
        }

        [UnityTest]
        public IEnumerator SwappingParentAndChild_DoesNotLoop()
        {
            var x = Add("X");
            var y = Add("Y", "X");
            var bx = Resolve("X");
            var by = Resolve("Y");
            x.parent = "Y";
            y.parent = "";
            Assert.AreEqual(bx, Resolve("X"));
            yield return ReadBuses(3);
            AssertParent(bx, by);
            AssertParent(by, NeziaEngine.MasterBus);
        }

        [UnityTest]
        public IEnumerator NewParent_IsCreatedForAnExistingBus()
        {
            var child = Add("Foot");
            var bus = Resolve("Foot");
            Add("SFX");
            child.parent = "SFX";
            Assert.AreEqual(bus, Resolve("Foot"));
            var parent = Resolve("SFX");
            yield return ReadBuses(3);
            AssertParent(bus, parent);
        }

        [UnityTest]
        public IEnumerator AddAndDelete_DoNotPileUpBuses()
        {
            Add("Keep", "Group 0");
            var group = Add("Group 0");
            var keep = Resolve("Keep");
            for (int i = 1; i <= 100; i++)
            {
                _mixer.EditableBuses.Remove(group);
                group = Add($"Group {i}");
                _mixer.EditableBuses[0].parent = group.name;
                Assert.AreEqual(keep, Resolve("Keep"), $"edit {i}");
                Assert.IsTrue(Resolve(group.name).IsValid, $"edit {i}");
            }
            group.muted = true;
            _mixer.EditableBuses.Remove(group);
            _mixer.EditableBuses[0].parent = "";
            Resolve("Keep");
            yield return ReadBuses(null);
            Assert.LessOrEqual(_count, 4);
            AssertParent(keep, NeziaEngine.MasterBus);
        }

        [Test]
        public void EffectValueEdits_KeepTheEffect_AndStructuralEditsReturnTheSlots()
        {
            var node = Add("BGM");
            var reverb = new NeziaMixerAsset.Reverb();
            node.effects.Add(reverb);
            Resolve("BGM");
            var fx = _mixer.ResolveEffect("BGM", 0);
            reverb.wet = 0.9f;
            reverb.enabled = false;
            Resolve("BGM");
            Assert.AreEqual(fx, _mixer.ResolveEffect("BGM", 0));

            for (int i = 0; i < 50; i++) // Reverb の既定の上限は 4
            {
                if (i % 2 == 0) node.effects.Insert(0, new NeziaMixerAsset.LowPass());
                else node.effects.RemoveAt(0);
                Resolve("BGM");
                var fxs = _mixer.ResolveEffects("BGM");
                Assert.IsTrue(fxs.Count == node.effects.Count && fxs.All(e => e.IsValid), $"edit {i}");
            }
            node.effects.Clear();
            Resolve("BGM");
            Assert.IsEmpty(_mixer.ResolveEffects("BGM"));
        }

        [Test]
        public void SkippedEffect_IsAddedOnceThereIsRoom()
        {
            var a = Add("A");
            for (int i = 0; i < 4; i++) a.effects.Add(new NeziaMixerAsset.Reverb());
            var b = Add("B");
            b.effects.Add(new NeziaMixerAsset.Reverb());
            Resolve("A");
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("Max Reverbs"));
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("飛ばします"));
            Resolve("B");
            Assert.IsFalse(_mixer.ResolveEffect("B", 0).IsValid);
            a.effects.RemoveAt(0);
            Resolve("A");
            Assert.IsTrue(_mixer.ResolveEffect("B", 0).IsValid);
        }

        [Test]
        public void Sends_AreKeptOnValueEdits_AndRebuiltOnStructuralEdits()
        {
            Add("Voice");
            var bgm = Add("BGM");
            bgm.effects.Add(new NeziaMixerAsset.Compressor());
            var duck = new NeziaMixerAsset.SendNode
            {
                source = "Voice",
                targetBus = "BGM",
                target = NeziaMixerAsset.SendTargetKind.CompressorSidechain,
            };
            _mixer.EditableSends.Add(duck);
            _mixer.Build();
            var send = _mixer.ResolveSends()[0];
            Assert.IsTrue(send.IsValid);
            duck.gain = 0.3f;
            duck.position = NeziaSendPosition.Pre;
            Edit();
            Assert.AreEqual(send, _mixer.ResolveSends()[0]);

            var extra = new NeziaMixerAsset.SendNode { source = "Voice", targetBus = "BGM" };
            for (int i = 0; i < 300; i++)
            {
                if (i % 2 == 0) _mixer.EditableSends.Add(extra);
                else _mixer.EditableSends.Remove(extra);
                Edit();
                var sends = _mixer.ResolveSends();
                Assert.IsTrue(sends.Count == _mixer.EditableSends.Count && sends.All(s => s.IsValid), $"edit {i}");
            }

            bgm.effects.Insert(0, new NeziaMixerAsset.LowPass()); // Compressor が 1 つ後ろへずれる
            duck.targetEffectIndex = 1;
            Edit();
            Assert.IsTrue(_mixer.ResolveSends()[0].IsValid);
            _mixer.EditableBuses.Remove(bgm);
            Edit();
            Assert.IsFalse(_mixer.ResolveSends()[0].IsValid);
        }

        // ─── 補助 ────────────────────────────────────────────────

        private int _count;

        private NeziaMixerAsset.BusNode Add(string name, string parent = "")
        {
            var node = new NeziaMixerAsset.BusNode { name = name, parent = parent, gain = 1f };
            _mixer.EditableBuses.Add(node);
            return node;
        }

        // Inspector は編集のたびにこれを呼ぶ。
        private void Edit() => _mixer.InvalidateResolvedCache();

        private NeziaBus Resolve(string name)
        {
            Edit();
            return _mixer.Resolve(name);
        }

        /// <summary>エンジンにあるバスを読む。<paramref name="expected"/> はマスターを含む本数。</summary>
        private IEnumerator ReadBuses(int? expected)
        {
            yield return new WaitForSecondsRealtime(0.3f);
            NeziaProfiler.Update();
            _count = NeziaProfiler.ReadBuses(_infos);
            if (expected.HasValue) Assert.AreEqual(expected.Value, _count);
        }

        private NeziaProfiler.BusInfo Info(NeziaBus bus)
            => _infos.Take(_count).Single(i => i.Index == bus.Id.index && i.Generation == bus.Id.generation);

        private void AssertParent(NeziaBus bus, NeziaBus parent)
        {
            var info = Info(bus);
            Assert.AreEqual((parent.Id.index, parent.Id.generation), (info.ParentIndex, info.ParentGeneration));
        }
    }
}
#endif
