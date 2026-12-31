using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.TestTools.Constraints;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace Nezia.Unity.Tests
{
    /// <summary>
    /// ゲームパラメータの結合テスト。マスター出力を録って、値を変えると音量が変わることを確かめる。
    /// </summary>
    public sealed class NeziaGameParameterTests
    {
        // カーブは値 0 で -20 dB (0.1 倍)、値 100 で 0 dB。
        private const float Low = 0.1f;

        private readonly List<Object> _objects = new();
        private readonly float[] _buffer = new float[8192];
        private NeziaMasterCapture _capture;
        private NeziaGameParameter _param;
        private NeziaAudioClip _clip;
        private float _peak;

        [SetUp]
        public void SetUp()
        {
            NeziaEngine.Shutdown(); // キャプチャを取れるのは、エンジンごとに 1 回だけ
            NeziaEngine.Initialize();
            NeziaEngine.SetMasterVolumeScale(1f); // エディタがミュートでも測れるようにする
            _capture = NeziaEngine.EnableMasterCapture();
            Assert.IsNotNull(_capture);
            _param = Parameter("rpm-test");
            _clip = Keep(NeziaAudioClip.CreateFromBytes(NeziaPlaybackTests.SineWav(0.5f)));
            _clip.LogicalName = "param-test";
            JsonUtility.FromJsonOverwrite("{\"_volume\":0.4,\"_loop\":true}", _clip);
        }

        [TearDown]
        public void TearDown()
        {
            NeziaEngine.StopAll();
            _capture?.Dispose();
            foreach (var o in _objects) Object.DestroyImmediate(o);
            _objects.Clear();
            NeziaEngine.Shutdown();
            NeziaEngine.Initialize();
#if UNITY_EDITOR
            NeziaEngine.SetMasterVolumeScale(UnityEditor.EditorUtility.audioMasterMute ? 0f : 1f);
#endif
        }

        // ─── 値 ──────────────────────────────────────────────────

        [UnityTest]
        public IEnumerator GlobalValue_MovesAPlayingSound()
        {
            Link(_clip, _param);
            NeziaEngine.PostEvent("param-test");
            yield return Peak();
            float low = _peak;
            Assert.Greater(low, 0.001f, "鳴っていない");
            Assert.IsTrue(NeziaEngine.SetParameter(_param, 100f));
            yield return Expect(low / Low, "鳴っている音に効いていない");
            Assert.IsTrue(NeziaEngine.SetParameter("RPM-Test", 0f)); // 名前。大文字小文字は区別しない
            yield return Expect(low, "名前で変えられない");
            Assert.IsTrue(NeziaEngine.SetParameter(NeziaLogicalId.FromName("rpm-test"), 100f));
            yield return Expect(low / Low, "論理 ID で変えられない");
        }

        [UnityTest]
        public IEnumerator GameObjectValue_AffectsOnlyThatGameObject_AndSurvivesReenabling()
        {
            Link(_clip, _param);
            var a = Go("a");
            var b = Go("b");
            Assert.IsTrue(NeziaEngine.SetParameter(_param, 100f, a)); // 鳴らす前に書いてよい
            NeziaEngine.PostEvent("param-test", b);
            yield return Peak();
            float low = _peak;
            NeziaEngine.StopAll();
            NeziaEngine.PostEvent("param-test", a);
            yield return Expect(low / Low, "GameObject の値が効いていない");

            a.SetActive(false); // エミッターを作り直しても、値は残る
            a.SetActive(true);
            NeziaEngine.PostEvent("param-test", a);
            yield return Expect(low / Low, "作り直した後に効いていない");
            NeziaEngine.ClearParameter(_param, a);
            yield return Expect(low, "全体の値に戻らない");
        }

        [UnityTest]
        public IEnumerator GameObjectValue_ReachesTheAudioSource()
        {
            Link(_clip, _param);
            var go = Go("source");
            var src = go.AddComponent<NeziaAudioSource>();
            src.playOnAwake = false;
            src.useClipDefaults = true;
            src.sound = _clip;
            src.Play();
            yield return Peak();
            float low = _peak;
            NeziaEngine.SetParameter(_param, 100f, go);
            yield return Expect(low / Low, "鳴っている Source に効いていない");
            src.enabled = false;
            src.enabled = true;
            src.Play();
            yield return Expect(low / Low, "作り直したエミッターに書かれていない");
        }

        [UnityTest]
        public IEnumerator RandomContainer_AppliesItsOwnParameters()
        {
            var random = Keep(ScriptableObject.CreateInstance<NeziaRandomContainer>());
            random.children = new NeziaSoundAsset[] { _clip };
            random.LogicalName = "param-random";
            JsonUtility.FromJsonOverwrite("{\"_volume\":0.4,\"_loop\":true}", random);
            Link(random, _param);
            NeziaEngine.PostEvent("param-random");
            yield return Peak();
            float low = _peak;
            NeziaEngine.SetParameter(_param, 100f);
            yield return Expect(low / Low, "Container の子に効いていない");
        }

        /// <summary>距離はエンジンが求める。横軸は実際の距離 (m)。</summary>
        [UnityTest]
        public IEnumerator Distance_IsTheValueItself()
        {
            _param.Configure(0f, 100f, 0f, source: NeziaGameParameterSource.Distance);
            Keep(new GameObject("listener")).AddComponent<NeziaAudioListener>();
            JsonUtility.FromJsonOverwrite(
                "{\"_volume\":0.4,\"_loop\":true,\"_spatialBlend\":1,\"_minDistance\":1000,\"_maxDistance\":2000}", _clip);
            Link(_clip, _param);
            var go = Go("far");
            go.transform.position = new Vector3(0f, 0f, 1f);
            NeziaEngine.PostEvent("param-test", go);
            yield return Peak();
            float near = _peak;
            go.transform.position = new Vector3(0f, 0f, 100f);
            yield return Expect(near * Mathf.Pow(10f, 0.2f * 99f / 20f), "距離で変わらない");
            LogAssert.Expect(LogType.Warning, new Regex("エンジンが求める"));
            Assert.IsFalse(NeziaEngine.SetParameter(_param, 1f));
        }

        /// <summary>範囲を変えると登録し直す。書いてある値は、全体も GameObject も残る。</summary>
        [UnityTest]
        public IEnumerator Reconfiguring_KeepsTheValues()
        {
            Link(_clip, _param);
            var go = Go("a");
            NeziaEngine.SetParameter(_param, 100f, go);
            NeziaEngine.PostEvent("param-test", go);
            yield return Peak();
            float high = _peak;
            NeziaEngine.StopAll();
            _param.Configure(0f, 200f, 0f);
            NeziaEngine.PostEvent("param-test", go);
            yield return Expect(high, "GameObject の値が消えた");
            NeziaEngine.ClearParameter(_param, go);
            yield return Expect(high * Low, "全体の値に戻らない");
            NeziaEngine.SetParameter(_param, 100f);
            _param.Configure(0f, 300f, 0f);
            NeziaEngine.StopAll();
            NeziaEngine.PostEvent("param-test", go);
            yield return Expect(high, "全体の値が消えた");
        }

        [Test]
        public void InvalidUse_WarnsInsteadOfThrowing()
        {
            LogAssert.Expect(LogType.Warning, new Regex("NaN"));
            Assert.IsFalse(NeziaEngine.SetParameter(_param, float.NaN));
            LogAssert.Expect(LogType.Warning, new Regex("'no-such' という名前"));
            Assert.IsFalse(NeziaEngine.SetParameter("no-such", 1f));
            Assert.IsFalse(NeziaEngine.SetParameter("no-such", 1f)); // 警告は 1 回だけ
            var late = Parameter("no-such"); // 後から読み込まれれば使える
            Assert.IsTrue(NeziaEngine.SetParameter("no-such", 1f));

            LogAssert.Expect(LogType.Warning, new Regex("登録できませんでした"));
            late.Configure(1f, 1f, 1f);
            Assert.IsFalse(NeziaEngine.SetParameter(late, 1f));
            Assert.IsFalse(NeziaEngine.SetParameter(late, 1f));
            late.Configure(0f, 1f, 1f); // 直せば使える
            Assert.IsTrue(NeziaEngine.SetParameter(late, 1f));

            Keep(Parameter("RPM-TEST"));
            LogAssert.Expect(LogType.Warning, new Regex("複数のゲームパラメータ"));
            Assert.IsTrue(NeziaEngine.SetParameter("rpm-test", 1f));
            LogAssert.NoUnexpectedReceived();
        }

        /// <summary>毎フレーム呼ぶので、GC の対象になるメモリを確保しない。</summary>
        [Test]
        public void SetParameter_DoesNotAllocate()
        {
            var go = Go("a");
            go.AddComponent<NeziaAudioSource>().playOnAwake = false;
            float v = 0f;
            void Set()
            {
                NeziaEngine.SetParameter(_param, ++v);
                NeziaEngine.SetParameter("rpm-test", ++v, go);
            }
            Set();
            Assert.That(Set, Is.Not.AllocatingGCMemory());
        }

        /// <summary>作って捨てるのを繰り返しても、上限 (既定 128) に達しない。</summary>
        [UnityTest]
        public IEnumerator DestroyedParameters_ReturnTheirSlots()
        {
            for (int i = 0; i < 300; i++)
            {
                var p = ScriptableObject.CreateInstance<NeziaGameParameter>();
                Assert.IsTrue(NeziaEngine.SetParameter(p, 1f), $"{i} 回目");
                Object.DestroyImmediate(p);
                if (i % 50 == 49) yield return new WaitForSecondsRealtime(0.1f);
            }
            LogAssert.NoUnexpectedReceived();
        }

        /// <summary>登録し直してもカーブが残らない (上限は 4096)。</summary>
        [UnityTest]
        public IEnumerator Reregistering_DoesNotLeakCurves()
        {
            Link(_clip, _param);
            for (int i = 0; i < 6000; i++)
            {
                _clip.InvalidateRegistration();
                Assert.IsTrue(Register(_clip), $"{i} 回目");
                if (i % 500 == 499) yield return new WaitForSecondsRealtime(0.05f);
            }
            // カーブを返すコマンドは 1 本に 1 件で、1 回のコールバックで 128 件まで。はけるのを待つ。
            yield return new WaitForSecondsRealtime(1.5f);
            NeziaEngine.PostEvent("param-test");
            yield return Peak();
            float low = _peak;
            Assert.Greater(low, 0.001f, "鳴っていない");
            NeziaEngine.SetParameter(_param, 100f);
            yield return Expect(low / Low, "カーブを作れなくなった");
        }

        // ─── Mixer ───────────────────────────────────────────────

        [UnityTest]
        public IEnumerator Bus_VolumeAndEffectFollowTheValue()
        {
            var node = new NeziaMixerAsset.BusNode { name = "BGM", parent = "", gain = 1f };
            node.parameters.Add(new NeziaBusParameter { parameter = _param, curve = Curve(-20f, 0f) });
            var muffle = Parameter("muffle");
            // 値 0 で 20 kHz、100 で 20 Hz。440 Hz の音がほとんど聞こえなくなる。
            var lpf = new NeziaMixerAsset.LowPass { cutoff = 20000f };
            lpf.parameters.Add(new NeziaEffectParameter { effectParameter = 0, parameter = muffle, curve = Curve(20000f, 20f) });
            node.effects.Add(lpf);
            var mixer = MixerOf(node);
            PlayThrough(mixer);
            yield return Peak();
            float low = _peak;
            Assert.Greater(low, 0.001f, "鳴っていない");
            NeziaEngine.SetParameter(_param, 100f);
            yield return Expect(low / Low, "バスの音量が変わらない");
            NeziaEngine.SetParameter(muffle, 100f);
            yield return Peak();
            Assert.Less(_peak, low, "エフェクトが変わらない");
            NeziaEngine.SetParameter(muffle, 0f);
            yield return Expect(low / Low, "エフェクトが戻らない");

            // 範囲を変えて登録し直しても、鳴っているバスのつなぎは新しい値に従う。
            _param.Configure(0f, 100f, 0f, 0f, 0f);
            yield return Expect(low / Low, "登録し直すと値が消える");
            NeziaEngine.SetParameter(_param, 0f);
            yield return Expect(low, "登録し直すとつなぎが切れる");
        }

#if UNITY_EDITOR
        /// <summary>Play Mode 中につなぎを足す・変える・外すと、鳴っているバスに反映される。</summary>
        [UnityTest]
        public IEnumerator Bus_LiveEditsAreApplied()
        {
            var node = new NeziaMixerAsset.BusNode { name = "BGM", parent = "", gain = 1f };
            var lpf = new NeziaMixerAsset.LowPass { cutoff = 20000f };
            node.effects.Add(lpf);
            var mixer = MixerOf(node);
            void Edit()
            {
                mixer.InvalidateResolvedCache();
                mixer.Resolve("BGM");
            }
            PlayThrough(mixer);
            yield return Peak();
            float full = _peak;

            var gain = new NeziaBusParameter { parameter = _param, curve = Curve(-20f, 0f) };
            node.parameters.Add(gain);
            Edit();
            yield return Expect(full * Low, "足したつなぎが効かない");
            gain.curve = Curve(-6.0206f, 0f);
            Edit();
            yield return Expect(full * 0.5f, "カーブの変更が効かない");
            node.parameters.Clear();
            Edit();
            yield return Expect(full, "外しても戻らない");

            var fx = new NeziaEffectParameter { parameter = _param, curve = Curve(20f, 20f) };
            lpf.parameters.Add(fx);
            Edit();
            yield return Peak();
            Assert.Less(_peak, full * 0.2f, "エフェクトのつなぎが効かない");
            lpf.parameters.Clear();
            Edit();
            yield return Expect(full, "エフェクトの設定した値に戻らない");

            // 消したバスを使い回しても、前のつなぎは残らない。
            node.parameters.Add(gain);
            Edit();
            mixer.EditableBuses.Clear();
            var next = new NeziaMixerAsset.BusNode { name = "SFX", parent = "", gain = 1f };
            mixer.EditableBuses.Add(next);
            mixer.InvalidateResolvedCache();
            Assert.IsTrue(mixer.Resolve("SFX").IsValid);
            yield return Expect(full, "前のバスのつなぎが残っている");

            // 上限 (64 件) を超えて編集を繰り返しても、つなぎがたまらない。
            next.parameters.Add(gain);
            for (int i = 0; i < 200; i++)
            {
                gain.curve = Curve(-i * 0.1f, 0f);
                mixer.InvalidateResolvedCache();
                mixer.Resolve("SFX");
            }
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Validate_ReportsParametersThatCannotWork()
        {
            var node = new NeziaMixerAsset.BusNode { name = "BGM", parent = "", gain = 1f };
            var auto = Parameter("auto");
            auto.Configure(0f, 1f, 0f, source: NeziaGameParameterSource.Direction);
            node.parameters.Add(new NeziaBusParameter { parameter = auto });
            var lpf = new NeziaMixerAsset.LowPass();
            for (int i = 0; i < 2; i++) lpf.parameters.Add(new NeziaEffectParameter { parameter = _param });
            node.effects.Add(lpf);
            var errors = MixerOf(node).Validate();
            Assert.AreEqual(2, errors.Count, string.Join("\n", errors));
        }
#endif

        // ─── 補助 ────────────────────────────────────────────────

        private T Keep<T>(T o) where T : Object
        {
            _objects.Add(o);
            return o;
        }

        private GameObject Go(string name) => Keep(new GameObject(name));

        private NeziaGameParameter Parameter(string name)
        {
            var p = Keep(ScriptableObject.CreateInstance<NeziaGameParameter>());
            p.LogicalName = name;
            p.Configure(0f, 100f, 0f, 0f, 0f);
            return p;
        }

        private static AnimationCurve Curve(float from, float to) => AnimationCurve.Linear(0f, from, 100f, to);

        private static unsafe bool Register(NeziaSoundAsset sound)
            => sound.TryGetSounds(NeziaEngine.RequireHandle(), out _, out _);

        private static void Link(NeziaSoundAsset sound, NeziaGameParameter parameter)
        {
            typeof(NeziaSoundAsset).GetField("_parameters", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(sound, new List<NeziaSoundParameter>
                {
                    new() { parameter = parameter, target = NeziaParameterTarget.Volume, curve = Curve(-20f, 0f) },
                });
            sound.InvalidateRegistration();
        }

        private NeziaMixerAsset MixerOf(params NeziaMixerAsset.BusNode[] nodes)
        {
            var mixer = Keep(ScriptableObject.CreateInstance<NeziaMixerAsset>());
            typeof(NeziaMixerAsset).GetField("buses", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(mixer, new List<NeziaMixerAsset.BusNode>(nodes));
            return mixer;
        }

        private void PlayThrough(NeziaMixerAsset mixer)
        {
            var src = Go("bgm").AddComponent<NeziaAudioSource>();
            src.playOnAwake = false;
            src.useClipDefaults = true;
            src.sound = _clip;
            src.outputBus = mixer.Resolve("BGM");
            src.Play();
        }

        private IEnumerator Expect(float want, string message)
        {
            yield return Peak();
            Assert.AreEqual(want, _peak, want * 0.05f, message);
        }

        /// <summary>今の状態が出力に届くのを待ってから、少しの間の出力のピークを測る。</summary>
        private IEnumerator Peak()
        {
            yield return new WaitForSecondsRealtime(0.2f);
            while (_capture.Read(_buffer, _buffer.Length) > 0) { }
            yield return new WaitForSecondsRealtime(0.1f);
            _peak = 0f;
            ulong n;
            while ((n = _capture.Read(_buffer, _buffer.Length)) > 0)
                for (ulong i = 0; i < n; i++) _peak = Mathf.Max(_peak, Mathf.Abs(_buffer[i]));
        }
    }
}
