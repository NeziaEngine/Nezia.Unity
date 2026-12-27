using System.Collections;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Nezia.Unity.Tests
{
    /// <summary>
    /// サウンドコーンの結合テスト。マスター出力を録って、音源の向きで音量が変わることを確かめる。
    /// </summary>
    public sealed class NeziaConeTests
    {
        private NeziaAudioClip _clip;
        private GameObject _go;
        private GameObject _listener;
        private NeziaMasterCapture _capture;
        private readonly float[] _buffer = new float[8192];

        [SetUp]
        public void SetUp()
        {
            NeziaEngine.Shutdown(); // キャプチャを取れるのは、エンジンごとに 1 回だけ
            NeziaEngine.Initialize();
            NeziaEngine.SetMasterVolumeScale(1f); // エディタがミュートでも測れるようにする
            _clip = NeziaAudioClip.CreateFromBytes(NeziaPlaybackTests.SineWav(0.5f));
            _clip.LogicalName = "cone-test";
            SetCone(true);
            _listener = new GameObject("listener");
            _listener.AddComponent<NeziaAudioListener>();
            _go = new GameObject("NeziaConeTests");
            _go.transform.position = new Vector3(0f, 0f, 1f);
            _capture = NeziaEngine.EnableMasterCapture();
            Assert.IsNotNull(_capture);
        }

        [TearDown]
        public void TearDown()
        {
            NeziaEngine.StopAll();
            _capture?.Dispose();
            NeziaEngine.DisableMasterCapture();
#if UNITY_EDITOR
            NeziaEngine.SetMasterVolumeScale(UnityEditor.EditorUtility.audioMasterMute ? 0f : 1f);
#endif
            Object.DestroyImmediate(_go);
            Object.DestroyImmediate(_listener);
            Object.DestroyImmediate(_clip);
        }

        [UnityTest]
        public IEnumerator Cone_FollowsTheGameObjectRotation_WithPostEvent()
        {
            Face(toward: true);
            var p = NeziaEngine.PostEvent("cone-test", _go);
            yield return ExpectsQuieterFromBehind();
            Assert.IsTrue(p.IsPlaying);
        }

        [UnityTest]
        public IEnumerator Cone_FollowsTheGameObjectRotation_WithAudioSource()
        {
            Face(toward: true);
            var src = Source(useClipDefaults: true);
            src.Play();
            yield return ExpectsQuieterFromBehind();
        }

        [UnityTest]
        public IEnumerator Cone_DoesNotAffectDropInMode()
        {
            var src = Source(useClipDefaults: false);
            src.spatialBlend = 1f;
            src.volume = 0.1f;
            Face(toward: true);
            src.Play();
            yield return Peak();
            float front = _peak;
            Face(toward: false);
            yield return Peak();
            Assert.Greater(front, 0.01f);
            Assert.AreEqual(front, _peak, front * 0.05f);
        }

        [UnityTest]
        public IEnumerator Cone_CanBeTurnedOffWhileRunning()
        {
            Face(toward: false);
            NeziaEngine.PostEvent("cone-test", _go);
            yield return Peak();
            float behind = _peak;
            NeziaEngine.StopAll();
            SetCone(false);
            NeziaEngine.PostEvent("cone-test", _go);
            yield return Peak();
            Assert.Greater(_peak, behind * 3f, "コーンを切った後の再生に効いていない");
        }

        [UnityTest]
        public IEnumerator Cone_WarnsOnceOverTheLimit()
        {
            LogAssert.Expect(LogType.Warning, new Regex("Max Filtered Voices"));
            for (int i = 0; i < 600; i++) NeziaEngine.PostEvent("cone-test", _go); // 既定の上限は 512
            yield return new WaitForSecondsRealtime(0.3f);
            NeziaEngine.PostEvent("cone-test", _go);
            yield return new WaitForSecondsRealtime(0.2f);
            LogAssert.NoUnexpectedReceived();
        }

        // ─── 補助 ────────────────────────────────────────────────

        private float _peak;

        private IEnumerator ExpectsQuieterFromBehind()
        {
            yield return Peak();
            float front = _peak;
            Assert.Greater(front, 0.01f, "鳴っていない");
            Face(toward: false);
            yield return Peak();
            Assert.AreEqual(front * 0.2f, _peak, front * 0.05f, "後ろを向くと Outer Volume になる");
            Face(toward: true);
            yield return Peak();
            Assert.AreEqual(front, _peak, front * 0.05f, "向き直ると元に戻る");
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

        private void Face(bool toward)
            => _go.transform.rotation = Quaternion.LookRotation(toward ? Vector3.back : Vector3.forward);

        private void SetCone(bool enabled)
        {
            JsonUtility.FromJsonOverwrite(
                "{\"_volume\":0.1,\"_loop\":true,\"_spatialBlend\":1,\"_cone\":{\"enabled\":" +
                (enabled ? "true" : "false") +
                ",\"innerAngle\":60,\"outerAngle\":180,\"outerVolume\":0.2,\"outerMuffle\":0}}", _clip);
            _clip.InvalidateRegistration();
        }

        private NeziaAudioSource Source(bool useClipDefaults)
        {
            var src = _go.AddComponent<NeziaAudioSource>();
            src.playOnAwake = false;
            src.loop = true;
            src.useClipDefaults = useClipDefaults;
            src.sound = _clip;
            return src;
        }
    }
}
