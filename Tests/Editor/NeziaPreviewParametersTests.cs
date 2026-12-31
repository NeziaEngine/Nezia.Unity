using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Nezia.Unity.Editor.Preview;
using UnityEngine;

namespace Nezia.Unity.Editor.Tests
{
    /// <summary>試聴に渡すゲームパラメータ。JSON は nezia-cli の proto の形。</summary>
    public sealed class NeziaPreviewParametersTests
    {
        private readonly List<Object> _objects = new();

        [TearDown]
        public void TearDown()
        {
            foreach (var o in _objects) Object.DestroyImmediate(o);
            _objects.Clear();
        }

        [Test]
        public void Sound_SendsDefinitionAndSampledCurve()
        {
            var rpm = Parameter("rpm \"x\"", 1000f, 8000f, 2000f);
            var sound = Sound(0f, Link(rpm, NeziaParameterTarget.Pitch, AnimationCurve.Linear(1000f, -5f, 8000f, 7f)));
            var json = NeziaPreviewJson.BuildClipJson(sound);
            StringAssert.Contains(
                "\"params\":[{\"target\":\"GAME_PARAM_TARGET_PITCH\",\"param\":{\"name\":\"rpm \\\"x\\\"\"," +
                "\"min\":1000,\"max\":8000,\"defaultValue\":2000,\"riseSeconds\":0.5,\"fallSeconds\":0.25},\"curve\":[-5,", json);
            var points = json[(json.IndexOf("\"curve\":[") + 9)..].Split(']')[0].Split(',');
            Assert.AreEqual(64, points.Length);
            Assert.AreEqual("7", points[63]);
            CollectionAssert.AreEqual(new[] { rpm }, NeziaPreviewParameters.Collect(sound));
        }

        /// <summary>実機で動かないつなぎは、既定値での値に固定し、スライダーも出さない。</summary>
        [Test]
        public void Distance_MovesOnlyIn3D()
        {
            var distance = Parameter("distance", 0f, 100f, 100f);
            distance.Configure(0f, 100f, 100f, 1f, 1f, NeziaGameParameterSource.Distance);
            var link = Link(distance, NeziaParameterTarget.Volume, AnimationCurve.Linear(0f, 0f, 100f, -20f));
            var flat = Sound(0f, link);
            StringAssert.Contains("\"riseSeconds\":0,\"fallSeconds\":0},\"curve\":[-20]", NeziaPreviewJson.BuildClipJson(flat));
            Assert.IsEmpty(NeziaPreviewParameters.Collect(flat));
            var spatial = Sound(1f, link);
            StringAssert.Contains("\"curve\":[0,", NeziaPreviewJson.BuildClipJson(spatial));
            Assert.AreEqual(1, NeziaPreviewParameters.Collect(spatial).Count);
        }

        [Test]
        public void UnusableLinks_AreSkippedLikeTheRuntime()
        {
            var ok = Parameter("ok", 0f, 1f, 0f);
            var bad = Parameter("bad", 1f, 1f, 1f);
            var curve = AnimationCurve.Linear(0f, 0f, 1f, 0f);
            var none = Sound(0f, null, Link(null, 0, curve), Link(bad, 0, curve), Link(ok, 0, new AnimationCurve()));
            StringAssert.DoesNotContain("params", NeziaPreviewJson.BuildClipJson(none));
            Assert.IsEmpty(NeziaPreviewParameters.Collect(none));
            var many = Sound(0f, Enumerable.Repeat(Link(ok, 0, curve), 6).ToArray());
            Assert.AreEqual(4, NeziaPreviewJson.BuildClipJson(many).Split("GAME_PARAM_TARGET").Length - 1);
        }

        [Test]
        public void Mixer_SendsBusAndEffectLinks()
        {
            var danger = Parameter("danger", 0f, 1f, 0f);
            var muffle = Parameter("muffle", 0f, 1f, 0f);
            var node = new NeziaMixerAsset.BusNode { name = "BGM", parent = "", gain = 1f };
            node.parameters.Add(new NeziaBusParameter { parameter = danger, curve = AnimationCurve.Linear(0f, 0f, 1f, -6f) });
            var lpf = new NeziaMixerAsset.LowPass();
            var cutoff = AnimationCurve.Linear(0f, 20000f, 1f, 200f);
            foreach (byte item in new byte[] { 1, 1, 9 }) // 2 つ目は重複、3 つ目は無い項目
                lpf.parameters.Add(new NeziaEffectParameter { effectParameter = item, parameter = muffle, curve = cutoff });
            node.effects.Add(lpf);
            var mixer = Make<NeziaMixerAsset>();
            mixer.EditableBuses.Add(node);

            var json = NeziaPreviewJson.BuildMixerJson(mixer);
            StringAssert.Contains("\"gain\":1.0,\"params\":[{\"target\":\"GAME_PARAM_TARGET_VOLUME\",\"param\":{\"name\":\"danger\"", json);
            StringAssert.Contains("},\"links\":[{\"effectParam\":1,\"param\":{\"name\":\"muffle\"", json);
            Assert.AreEqual(1, json.Split("effectParam").Length - 1);

            // 音のパラメータが先。同じものは 1 回だけ。
            var sound = Sound(0f, Link(muffle, 0, AnimationCurve.Linear(0f, 0f, 1f, 0f)));
            Set(sound, "_outputMixerAsset", mixer);
            CollectionAssert.AreEqual(new[] { muffle, danger }, NeziaPreviewParameters.Collect(sound));
        }

        [Test]
        public void Values_AreKeptAndClamped()
        {
            var p = Parameter("preview-value-test", 0f, 10f, 3f);
            UnityEditor.SessionState.EraseFloat(
                "Nezia.Preview.Parameter." + NeziaLogicalId.FromName(p.LogicalName).Value);
            Assert.AreEqual(3f, NeziaPreviewParameters.GetValue(p));
            NeziaPreviewParameters.SetValue(p, 8f);
            Assert.AreEqual(8f, NeziaPreviewParameters.GetValue(p));
            p.Configure(0f, 5f, 3f);
            Assert.AreEqual(5f, NeziaPreviewParameters.GetValue(p));
            Assert.AreEqual("param set \"a b\" -1.5 \"c\" 1E-05",
                NeziaPreviewParameters.SetArguments(new Dictionary<string, float> { ["a b"] = -1.5f, ["c"] = 1e-5f }));
        }

        private T Make<T>() where T : ScriptableObject
        {
            var o = ScriptableObject.CreateInstance<T>();
            _objects.Add(o);
            return o;
        }

        private NeziaGameParameter Parameter(string name, float min, float max, float def)
        {
            var p = Make<NeziaGameParameter>();
            p.LogicalName = name;
            p.Configure(min, max, def, 0.5f, 0.25f);
            return p;
        }

        private static NeziaSoundParameter Link(NeziaGameParameter p, NeziaParameterTarget target, AnimationCurve curve)
            => new() { parameter = p, target = target, curve = curve };

        private NeziaSoundAsset Sound(float spatialBlend, params NeziaSoundParameter[] links)
        {
            var s = Make<NeziaRandomContainer>();
            Set(s, "_spatialBlend", spatialBlend);
            Set(s, "_parameters", links.ToList());
            return s;
        }

        private static void Set(NeziaSoundAsset s, string field, object value)
            => typeof(NeziaSoundAsset).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(s, value);
    }
}
