using System;
using Nezia.Native;

namespace Nezia.Unity
{
    /// <summary>
    /// <see cref="NeziaEngine.PostEvent(NeziaEventAsset, UnityEngine.GameObject)"/> 1 回で生まれた再生のハンドル。
    /// 使わなければ捨ててよい。終わった再生への操作は何もしない。
    /// </summary>
    public readonly struct NeziaPlaying : IEquatable<NeziaPlaying>
    {
        internal readonly NeziaPlayingId Id;

        internal NeziaPlaying(NeziaPlayingId id) { Id = id; }

        /// <summary>呼び出しが受け付けられなかったことを表す値。</summary>
        public static NeziaPlaying Invalid
            => new NeziaPlaying(new NeziaPlayingId { index = uint.MaxValue, generation = 0 });

        /// <summary>呼び出しが受け付けられたか (終わっているかは <see cref="IsPlaying"/>)。</summary>
        public bool IsValid => Id.index != uint.MaxValue;

        /// <summary>ボイスか遅延付きのアクションが残っているか。</summary>
        public unsafe bool IsPlaying
            => IsValid && NeziaEngine.IsInitialized
               && LibNezia.nezia_playing_is_alive(NeziaEngine.RequireHandle(), Id) != 0;

        /// <summary>この再生だけを止める。まだ実行していない遅延付きのアクションも取り消す。</summary>
        public unsafe void Stop(float fadeSeconds = 0f)
        {
            if (!IsValid || !NeziaEngine.IsInitialized) return;
            Check(LibNezia.nezia_playing_stop(NeziaEngine.RequireHandle(), Id, fadeSeconds), "stop playing");
        }

        /// <summary>この再生を一時停止する。</summary>
        public unsafe void Pause()
        {
            if (!IsValid || !NeziaEngine.IsInitialized) return;
            Check(LibNezia.nezia_playing_pause(NeziaEngine.RequireHandle(), Id), "pause playing");
        }

        /// <summary>一時停止した再生を再開する。</summary>
        public unsafe void Resume()
        {
            if (!IsValid || !NeziaEngine.IsInitialized) return;
            Check(LibNezia.nezia_playing_resume(NeziaEngine.RequireHandle(), Id), "resume playing");
        }

        // InvalidHandle は既に終わった再生。
        private static void Check(NeziaResult r, string what)
        {
            if (r != NeziaResult.InvalidHandle) NeziaException.ThrowIfError(r, what);
        }

        public bool Equals(NeziaPlaying other) => Id.index == other.Id.index && Id.generation == other.Id.generation;
        public override bool Equals(object obj) => obj is NeziaPlaying p && Equals(p);
        public override int GetHashCode() => unchecked((int)(Id.index * 397 ^ Id.generation));
        public static bool operator ==(NeziaPlaying a, NeziaPlaying b) => a.Equals(b);
        public static bool operator !=(NeziaPlaying a, NeziaPlaying b) => !a.Equals(b);
    }
}
