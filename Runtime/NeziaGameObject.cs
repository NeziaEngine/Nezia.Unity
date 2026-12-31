using System.Collections.Generic;
using Nezia.Native;
using UnityEngine;

namespace Nezia.Unity
{
    /// <summary>
    /// <see cref="NeziaEngine.PostEvent(NeziaEventAsset, GameObject)"/> の対象の GameObject に自動で付く、
    /// GameObject とエミッターの対応付け。手で付ける必要はない。
    /// <see cref="NeziaEngine.SetSwitch"/> と
    /// <see cref="NeziaEngine.SetParameter(NeziaGameParameter, float, GameObject)"/> で設定した、
    /// この GameObject の値も持つ。
    ///
    /// <para>
    /// 最初の Event でエミッターを取得し、無効化 (<c>OnDisable</c>) で破棄する (Event の音は止まる)。
    /// <see cref="NeziaAudioSource"/> のエミッターとは別に持つ。Source の上書き (音量・3D・出力先など) は
    /// Source 自身の再生だけに効き、Event の音には効かないため。
    /// </para>
    /// </summary>
    [AddComponentMenu("")]
    [DisallowMultipleComponent]
    internal sealed class NeziaGameObject : MonoBehaviour, INeziaPlayingOwner, INeziaSpatialOwner
    {
        private NeziaEmitterId _emitter;
        private bool _hasEmitter;
        private int _generation;
        private int _spatialIndex = -1;
        // まだ終わっていない Event の数。0 になったら位置の送信をやめる。
        private int _playingCount;
        private static bool s_warnedEmitterLimit;

        /// <summary>
        /// Event を呼ぶエミッターを返す。上限に達していればグローバルエミッター (位置なし)。
        /// </summary>
        internal unsafe NeziaEmitterId EnsureEmitter(Nezia.Native.NeziaEngine* engine)
        {
            if (_generation != NeziaEngine.Generation)
            {
                // エンジンが作り直された。前のエミッターと再生はもう無い。
                _generation = NeziaEngine.Generation;
                _hasEmitter = false;
                _playingCount = 0;
                _spatialIndex = -1;
            }
            if (!_hasEmitter)
            {
                var e = LibNezia.nezia_emitter_create(engine);
                if (e.index == uint.MaxValue)
                {
                    if (!s_warnedEmitterLimit)
                    {
                        s_warnedEmitterLimit = true;
                        Debug.LogWarning(
                            "[Nezia] エミッター数の上限に達したため、位置なし (グローバルエミッター) で再生します。");
                    }
                    return LibNezia.nezia_engine_global_emitter(engine);
                }
                _emitter = e;
                _hasEmitter = true;
                ApplyValues(engine, e);
            }
            // 位置は再生より先に書く (最初のコールバックから正しい位置で鳴らす)。
            // 毎フレームの送信に載っていれば、それが書いている。
            if (_spatialIndex < 0) NeziaSpatialUpdater.WriteNow(engine, _emitter, transform);
            return _emitter;
        }

        // ─── Switch の値 ─────────────────────────────────────────
        //
        // エミッターは無効化や最初の再生で作り直されるので、値はここに持ち、作るたびに書く。
        // 同じ GameObject の NeziaAudioSource のエミッターにも同じ値を書く。

        // ネイティブの上限 (エミッター 1 つあたりの上書き数)。
        private const int MaxSwitches = 4;
        private List<(NeziaSwitchGroup group, string value)> _switches;
        private static readonly List<NeziaAudioSource> s_sources = new();

        internal unsafe bool SetSwitch(Nezia.Native.NeziaEngine* engine, NeziaSwitchGroup group, string value)
        {
            _switches ??= new List<(NeziaSwitchGroup, string)>(MaxSwitches);
            _switches.RemoveAll(s_isDestroyed);
            int i = IndexOf(group);
            if (i >= 0) _switches[i] = (group, value);
            else if (_switches.Count < MaxSwitches) _switches.Add((group, value));
            else
            {
                Debug.LogWarning(
                    $"[Nezia] '{name}' で上書きできる Switch Group は {MaxSwitches} つまでです " +
                    $"({group.name} は設定されません)。", this);
                return false;
            }
            WriteToEmitters(engine, group, value);
            return true;
        }

        internal unsafe void ClearSwitch(Nezia.Native.NeziaEngine* engine, NeziaSwitchGroup group)
        {
            int i = IndexOf(group);
            if (i < 0) return;
            _switches.RemoveAt(i);
            WriteToEmitters(engine, group, null);
        }

        /// <summary>新しく作ったエミッターに、この GameObject の値を書く。</summary>
        internal unsafe void ApplyValues(Nezia.Native.NeziaEngine* engine, NeziaEmitterId emitter)
        {
            if (_switches != null)
                foreach (var (group, value) in _switches)
                    if (group != null) Write(engine, emitter, group, value);
            if (_parameters != null)
                foreach (var (parameter, value) in _parameters)
                    if (parameter != null) Write(engine, emitter, parameter, value);
        }

        private static readonly System.Predicate<(NeziaSwitchGroup group, string value)> s_isDestroyed =
            s => s.group == null;

        private int IndexOf(NeziaSwitchGroup group)
        {
            for (int i = 0; i < (_switches?.Count ?? 0); i++)
                if (ReferenceEquals(_switches[i].group, group)) return i;
            return -1;
        }

        private unsafe void WriteToEmitters(Nezia.Native.NeziaEngine* engine, NeziaSwitchGroup group, string value)
        {
            if (_hasEmitter && _generation == NeziaEngine.Generation) Write(engine, _emitter, group, value);
            GetComponents(s_sources);
            foreach (var s in s_sources)
                if (s.TryGetOwnEmitter(out var e)) Write(engine, e, group, value);
            s_sources.Clear();
        }

        /// <summary><paramref name="value"/> が null なら上書きを外す。</summary>
        private static unsafe void Write(
            Nezia.Native.NeziaEngine* engine, NeziaEmitterId emitter, NeziaSwitchGroup group, string value)
        {
            if (!group.TryGetNative(engine, out var id)) return;
            if (value == null) LibNezia.nezia_emitter_clear_switch(engine, emitter, id);
            else if (group.TryGetValue(value, out var v)) LibNezia.nezia_emitter_set_switch(engine, emitter, id, v);
        }

        // ─── ゲームパラメータの値 ────────────────────────────────
        //
        // Switch と同じく値はここに持ち、エミッターを作るたびに書く。エミッターが無い間は、
        // ネイティブの上書きの枠を使わない。

        private List<(NeziaGameParameter parameter, float value)> _parameters;
        private static int s_warnedOverrideGeneration;

        internal unsafe bool SetParameter(
            Nezia.Native.NeziaEngine* engine, NeziaGameParameter parameter, float value)
        {
            _parameters ??= new List<(NeziaGameParameter, float)>();
            int i = IndexOf(parameter);
            if (i >= 0) _parameters[i] = (parameter, value);
            else
            {
                _parameters.RemoveAll(static p => p.parameter == null);
                _parameters.Add((parameter, value));
            }
            return WriteToEmitters(engine, parameter, value);
        }

        internal unsafe void ClearParameter(Nezia.Native.NeziaEngine* engine, NeziaGameParameter parameter)
        {
            int i = IndexOf(parameter);
            if (i < 0) return;
            _parameters.RemoveAt(i);
            WriteToEmitters(engine, parameter, null);
        }

        /// <summary>登録し直したゲームパラメータの値を、すべての GameObject について書き直す。</summary>
        internal static unsafe void RewriteParameter(
            Nezia.Native.NeziaEngine* engine, NeziaGameParameter parameter)
        {
            foreach (var o in Resources.FindObjectsOfTypeAll<NeziaGameObject>())
            {
                int i = o.IndexOf(parameter);
                if (i >= 0) o.WriteToEmitters(engine, parameter, o._parameters[i].value);
            }
        }

        private int IndexOf(NeziaGameParameter parameter)
        {
            for (int i = 0; i < (_parameters?.Count ?? 0); i++)
                if (ReferenceEquals(_parameters[i].parameter, parameter)) return i;
            return -1;
        }

        private unsafe bool WriteToEmitters(
            Nezia.Native.NeziaEngine* engine, NeziaGameParameter parameter, float? value)
        {
            bool ok = true;
            if (_hasEmitter && _generation == NeziaEngine.Generation) ok = Write(engine, _emitter, parameter, value);
            GetComponents(s_sources);
            foreach (var s in s_sources)
                if (s.TryGetOwnEmitter(out var e)) ok &= Write(engine, e, parameter, value);
            s_sources.Clear();
            return ok;
        }

        /// <summary><paramref name="value"/> が null なら上書きを外す。</summary>
        private static unsafe bool Write(
            Nezia.Native.NeziaEngine* engine, NeziaEmitterId emitter, NeziaGameParameter parameter, float? value)
        {
            if (!parameter.TryGetNative(engine, out var id)) return false;
            if (value is not { } v)
            {
                LibNezia.nezia_emitter_clear_game_param(engine, emitter, id);
                return true;
            }
            if (LibNezia.nezia_emitter_set_game_param(engine, emitter, id, v) == NeziaResult.Ok) return true;
            if (parameter.Source == NeziaGameParameterSource.Game && s_warnedOverrideGeneration != NeziaEngine.Generation)
            {
                s_warnedOverrideGeneration = NeziaEngine.Generation;
                Debug.LogWarning(
                    "[Nezia] GameObject ごとのゲームパラメータの値が上限に達したため、全体の値を使います。" +
                    "NeziaSettings の Engine Config の Max Parameter Overrides で増やせます。");
            }
            return false;
        }

        /// <summary>このエミッターで Event が始まった。終わるまで位置を毎フレーム送る。</summary>
        internal void OnPlayingStarted()
        {
            _playingCount++;
            if (_hasEmitter && _spatialIndex < 0)
                _spatialIndex = NeziaSpatialUpdater.Register(this, transform, _emitter);
        }

        void INeziaPlayingOwner.OnPlayingEnded(NeziaPlayingId playing)
        {
            if (_playingCount > 0 && --_playingCount == 0) UnregisterSpatial();
        }

        void INeziaSpatialOwner.NotifySpatialIndexChanged(int newIndex) => _spatialIndex = newIndex;

        private void UnregisterSpatial()
        {
            if (_spatialIndex >= 0 && NeziaEngine.IsInitialized && _generation == NeziaEngine.Generation)
                NeziaSpatialUpdater.Unregister(_spatialIndex);
            _spatialIndex = -1;
        }

        private unsafe void OnDisable()
        {
            UnregisterSpatial();
            // 音を止めて破棄する。止めた Event の終了は後から通知で届き、_playingCount が減る。
            if (_hasEmitter && NeziaEngine.IsInitialized && _generation == NeziaEngine.Generation)
                LibNezia.nezia_emitter_destroy(NeziaEngine.RequireHandle(), _emitter, 1);
            _hasEmitter = false;
        }
    }
}
