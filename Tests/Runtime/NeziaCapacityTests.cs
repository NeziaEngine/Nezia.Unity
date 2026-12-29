using System.Collections.Generic;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Nezia.Unity.Tests
{
    /// <summary>
    /// バス・Reverb・Compressor の上限の結合テスト。<see cref="NeziaSettings"/> の値がエンジンに届くことと、
    /// 上限を超えた分を例外にせず飛ばすことを確かめる。
    /// </summary>
    public sealed class NeziaCapacityTests
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic;
        private static readonly FieldInfo s_instanceField = typeof(NeziaSettings).GetField("s_instance", Private);

        private object _previousSettings;
        private NeziaSettings _settings;
        private NeziaMixerAsset _mixer;

        [SetUp]
        public void SetUp()
        {
            NeziaEngine.Shutdown();
            _previousSettings = s_instanceField.GetValue(null);
            _settings = ScriptableObject.CreateInstance<NeziaSettings>();
            _mixer = ScriptableObject.CreateInstance<NeziaMixerAsset>();
        }

        [TearDown]
        public void TearDown()
        {
            NeziaEngine.Shutdown();
            s_instanceField.SetValue(null, _previousSettings);
            Object.DestroyImmediate(_mixer);
            Object.DestroyImmediate(_settings);
            NeziaEngine.Initialize();
        }

        [Test]
        public void Defaults_MatchTheNativeDefaults()
        {
            Start(overrideConfig: false);
            Assert.AreEqual(_settings.MaxBuses, NeziaEngine.Config.max_buses);
            Assert.AreEqual(_settings.MaxReverbs, NeziaEngine.Config.max_reverbs);
            Assert.AreEqual(_settings.MaxCompressors, NeziaEngine.Config.max_compressors);
        }

        [Test]
        public void Settings_AreIgnored_WhenOverrideIsOff()
        {
            Start(overrideConfig: false, buses: 2);
            Assert.IsTrue(NeziaBus.Create().IsValid);
            Assert.IsTrue(NeziaBus.Create().IsValid);
        }

        [Test]
        public void Settings_LimitBusesAndEffects()
        {
            Start(overrideConfig: true, buses: 3, reverbs: 2, compressors: 1);
            var a = NeziaBus.Create();
            var b = NeziaBus.Create();
            Assert.IsTrue(a.IsValid && b.IsValid);
            LogAssert.Expect(LogType.Warning, new Regex("Max Buses"));
            Assert.IsFalse(NeziaBus.Create().IsValid); // 3 本目 + マスターで 4 本

            Assert.IsTrue(a.AddEffect(NeziaEffectKind.Reverb).IsValid);
            Assert.IsTrue(b.AddEffect(NeziaEffectKind.Reverb).IsValid);
            LogAssert.Expect(LogType.Warning, new Regex("Max Reverbs"));
            Assert.IsFalse(b.AddEffect(NeziaEffectKind.Reverb).IsValid);

            Assert.IsTrue(a.AddEffect(NeziaEffectKind.Compressor).IsValid);
            LogAssert.Expect(LogType.Warning, new Regex("Max Compressors"));
            Assert.IsFalse(a.AddEffect(NeziaEffectKind.Compressor).IsValid);
        }

        [Test]
        public void Settings_CanRaiseTheLimits()
        {
            Start(overrideConfig: true, buses: 64, reverbs: 6);
            for (int i = 0; i < 63; i++) Assert.IsTrue(NeziaBus.Create().IsValid, $"bus {i}");
            var bus = NeziaEngine.MasterBus;
            for (int i = 0; i < 6; i++) Assert.IsTrue(bus.AddEffect(NeziaEffectKind.Reverb).IsValid, $"reverb {i}");
        }

        [Test]
        public void Mixer_SkipsOnlyTheEffectOverTheLimit()
        {
            Start(overrideConfig: true, buses: 8, reverbs: 0);
            var node = new NeziaMixerAsset.BusNode { name = "BGM", parent = "", gain = 1f };
            node.effects.Add(new NeziaMixerAsset.Reverb());
            node.effects.Add(new NeziaMixerAsset.LowPass());
            SetBuses(node);

            LogAssert.Expect(LogType.Warning, new Regex("Max Reverbs"));
            LogAssert.Expect(LogType.Warning, new Regex(@"'BGM' のエフェクト\[0\]"));
            Assert.IsTrue(_mixer.Resolve("BGM").IsValid);
            Assert.IsFalse(_mixer.ResolveEffect("BGM", 0).IsValid);
            Assert.IsTrue(_mixer.ResolveEffect("BGM", 1).IsValid);
        }

        [Test]
        public void Mixer_BusOverTheLimit_IsInvalidInsteadOfThrowing()
        {
            Start(overrideConfig: true, buses: 1);
            var node = new NeziaMixerAsset.BusNode { name = "BGM", parent = "", gain = 1f, muted = true };
            node.effects.Add(new NeziaMixerAsset.LowPass());
            SetBuses(node);

            LogAssert.Expect(LogType.Warning, new Regex("Max Buses"));
            LogAssert.Expect(LogType.Warning, new Regex("バス 'BGM' を作れませんでした"));
            Assert.IsFalse(_mixer.Resolve("BGM").IsValid);
            Assert.IsFalse(_mixer.ResolveEffect("BGM", 0).IsValid);
        }

        private void Start(bool overrideConfig, uint buses = 32, uint reverbs = 4, uint compressors = 4)
        {
            Set("_overrideEngineConfig", overrideConfig);
            Set("_maxBuses", buses);
            Set("_maxReverbs", reverbs);
            Set("_maxCompressors", compressors);
            s_instanceField.SetValue(null, _settings);
            NeziaEngine.Initialize();
        }

        private void Set(string field, object value)
            => typeof(NeziaSettings).GetField(field, Private).SetValue(_settings, value);

        private void SetBuses(params NeziaMixerAsset.BusNode[] nodes)
            => typeof(NeziaMixerAsset).GetField("buses", Private)
                .SetValue(_mixer, new List<NeziaMixerAsset.BusNode>(nodes));
    }
}
