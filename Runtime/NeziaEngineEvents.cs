using System;
using System.Collections.Generic;
using Nezia.Native;
using UnityEngine;

namespace Nezia.Unity
{
    // Event の呼び出し (PostEvent) と、Event からの通知。
    public static partial class NeziaEngine
    {
        // NeziaNotification::kind / reason (FFI の NEZIA_NOTIFICATION_*)。csbindgen は定数を出さない。
        private const byte NotificationUserNotify = 4;
        private const byte NotificationEventFailed = 5;
        private const byte NotificationFilteredVoiceOverflow = 15;
        private const byte EventFailUnknownId = 1;

#if UNITY_EDITOR || DEVELOPMENT_BUILD
        // 名前で呼んだ、まだ終わっていない再生。名前が見つからなかったときの警告に使う。
        private static readonly Dictionary<ulong, (string name, NeziaLogicalId id)> s_postedNames = new();
        private static bool s_warnedConeOverflow;
        private static bool s_warnedParameterOverflow;
#endif

        /// <summary>
        /// Event の <c>Notify</c> アクションが実行されたときに、メインスレッド (フレームの末尾) で呼ばれる。
        /// 引数は、その再生と、アクションに設定した <c>tag</c>。
        /// </summary>
        public static event Action<NeziaPlaying, uint> UserNotified;

        /// <summary>
        /// Event を呼ぶ。
        /// <paramref name="gameObject"/> を渡すと、その位置で鳴り、無効化 / 破棄されると止まる。
        /// 省略すると、位置を持たない音 (UI・BGM など) になる。
        /// </summary>
        /// <returns>再生のハンドル。受け付けられなければ <see cref="NeziaPlaying.Invalid"/>。</returns>
        public static unsafe NeziaPlaying PostEvent(NeziaEventAsset eventAsset, GameObject gameObject = null)
        {
            if (eventAsset == null) throw new ArgumentNullException(nameof(eventAsset));
            var engine = RequireHandle();
            if (!eventAsset.TryGetEvent(engine, out var id)) return NeziaPlaying.Invalid;
            if (!TryGetEmitter(engine, gameObject, out var emitter, out var owner)) return NeziaPlaying.Invalid;
            return Track(LibNezia.nezia_event_post(engine, id, emitter), owner);
        }

        /// <summary>
        /// 名前で呼ぶ。名前が Event ならその Event を、サウンド (<see cref="NeziaSoundAsset"/>) なら
        /// その再生を行う。名前はアセットの <c>LogicalName</c> (既定はアセット名) で、大文字小文字は区別しない。
        ///
        /// <para>
        /// 呼べるのは <b>読み込み済みのアセットだけ</b> (シーンやほかのアセットから参照されている、
        /// Resources / Addressables で読み込んだ、など)。見つからない場合は開発ビルドで警告を出す。
        /// </para>
        /// </summary>
        /// <returns>再生のハンドル。名前が見つからない場合も返り、次のフレームまでに終わる。</returns>
        public static NeziaPlaying PostEvent(string name, GameObject gameObject = null)
            => PostNamed(NeziaLogicalId.FromName(name), name, gameObject);

        /// <summary><see cref="PostEvent(string, GameObject)"/> と同じ。ハッシュを計算済みの名前で呼ぶ。</summary>
        public static NeziaPlaying PostEvent(NeziaLogicalId id, GameObject gameObject = null)
            => PostNamed(id, null, gameObject);

        private static unsafe NeziaPlaying PostNamed(NeziaLogicalId id, string name, GameObject gameObject)
        {
            var engine = RequireHandle();
            NeziaNames.EnsureRegistered(id, name);
            if (!TryGetEmitter(engine, gameObject, out var emitter, out var owner)) return NeziaPlaying.Invalid;
            var playing = Track(LibNezia.nezia_event_post_by_name(engine, id.Value, emitter), owner);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (playing.IsValid) s_postedNames[PlayingKey(playing.Id)] = (name, id);
#endif
            return playing;
        }

        private static unsafe bool TryGetEmitter(
            global::Nezia.Native.NeziaEngine* engine, GameObject gameObject,
            out NeziaEmitterId emitter, out NeziaGameObject owner)
        {
            owner = null;
            if (ReferenceEquals(gameObject, null))
            {
                emitter = LibNezia.nezia_engine_global_emitter(engine);
                return true;
            }
            emitter = default;
            if (gameObject == null)
            {
                Debug.LogWarning("[Nezia] 破棄済みの GameObject で PostEvent が呼ばれました。");
                return false;
            }
            if (!gameObject.TryGetComponent(out owner)) owner = gameObject.AddComponent<NeziaGameObject>();
            if (!owner.isActiveAndEnabled)
            {
                Debug.LogWarning(
                    $"[Nezia] 無効な GameObject '{gameObject.name}' で PostEvent が呼ばれました。", gameObject);
                return false;
            }
            emitter = owner.EnsureEmitter(engine);
            return true;
        }

        private static NeziaPlaying Track(NeziaPlayingId playing, NeziaGameObject owner)
        {
            if (playing.index != uint.MaxValue && owner != null)
            {
                TrackPlaying(playing, owner);
                owner.OnPlayingStarted();
            }
            return new NeziaPlaying(playing);
        }

        private static void ClearEventState()
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            s_postedNames.Clear();
            s_warnedConeOverflow = false;
            s_warnedParameterOverflow = false;
#endif
        }

        /// <summary>Event に関する通知を処理する (<see cref="PollNotifications"/> から)。</summary>
        private static void DispatchEventNotification(in NeziaNotification n, NeziaPlayingId playing)
        {
            switch (n.kind)
            {
                case NotificationUserNotify:
                    // 購読側の例外で、残りの通知の処理を止めない。
                    try { UserNotified?.Invoke(new NeziaPlaying(playing), n.c); }
                    catch (Exception e) { Debug.LogException(e); }
                    break;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                case NotificationEventFailed when n.reason == EventFailUnknownId:
                    s_postedNames.TryGetValue(PlayingKey(playing), out var posted);
                    Debug.LogWarning(
                        $"[Nezia] PostEvent: '{posted.name ?? posted.id.ToString()}' という名前の Event / サウンドが見つかりません " +
                        "(アセットが読み込まれているか、LogicalName を確認してください)。");
                    break;
                case NotificationFilteredVoiceOverflow when !s_warnedConeOverflow:
                    s_warnedConeOverflow = true;
                    Debug.LogWarning(
                        "[Nezia] サウンドコーンを同時に使えるボイスの上限を超えたため、コーンなしで鳴らしました。" +
                        "NeziaSettings の Engine Config の Max Filtered Voices で増やせます。");
                    break;
                case NotificationParamVoiceOverflow when !s_warnedParameterOverflow:
                    s_warnedParameterOverflow = true;
                    Debug.LogWarning(
                        "[Nezia] ゲームパラメータのカーブを同時に使えるボイスの上限を超えたため、カーブの一部または全部なしで鳴らしました。" +
                        "NeziaSettings の Engine Config の Max Parameter Voices (Low Pass は Max Filtered Voices も) で増やせます。");
                    break;
                case NotificationEventEnded:
                    s_postedNames.Remove(PlayingKey(playing));
                    break;
#endif
            }
        }
    }
}
