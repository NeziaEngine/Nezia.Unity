using System;

namespace Nezia.Unity
{
    /// <summary>
    /// <see cref="NeziaAudioSource"/> が Clip (NeziaSoundAsset) 値より Source 値を
    /// 優先しているプロパティ群 (IP-4 per-property override の写像)。
    /// </summary>
    [Flags]
    internal enum NeziaSourceOverrides
    {
        None = 0,
        OutputBus = 1 << 0,
        Spatial = 1 << 1,
        Attenuation = 1 << 2,
        Doppler = 1 << 3,
        Priority = 1 << 4,
        Loop = 1 << 5,
    }
}
