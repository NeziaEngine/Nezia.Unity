using System;

namespace Nezia.Unity
{
    /// <summary>
    /// 名前から計算した論理 ID (FNV-1a 32bit)。ASCII の大文字小文字は区別しない。
    /// nezia-core (Rust) の <c>LogicalId::from_name</c> と同じ値になる。
    /// 毎フレーム呼ぶ名前は、これを <c>static readonly</c> に持っておくとハッシュ計算を省ける。
    /// </summary>
    public readonly struct NeziaLogicalId : IEquatable<NeziaLogicalId>
    {
        /// <summary>ハッシュ値。</summary>
        public readonly uint Value;

        public NeziaLogicalId(uint value) { Value = value; }

        /// <summary>名前から作る (UTF-8 のバイト列をハッシュする。確保なし)。</summary>
        public static NeziaLogicalId FromName(string name)
        {
            if (name == null) throw new ArgumentNullException(nameof(name));
            uint h = 0x811c9dc5;
            for (int i = 0; i < name.Length; i++)
            {
                uint c = name[i];
                if (c < 0x80)
                {
                    if (c >= 'A' && c <= 'Z') c += 'a' - 'A';
                    h = Step(h, c);
                    continue;
                }
                if (c < 0x800)
                {
                    h = Step(h, 0xC0 | (c >> 6));
                    h = Step(h, 0x80 | (c & 0x3F));
                    continue;
                }
                if (char.IsHighSurrogate((char)c) && i + 1 < name.Length && char.IsLowSurrogate(name[i + 1]))
                {
                    c = (uint)char.ConvertToUtf32((char)c, name[++i]);
                    h = Step(h, 0xF0 | (c >> 18));
                    h = Step(h, 0x80 | ((c >> 12) & 0x3F));
                }
                else
                {
                    if (char.IsSurrogate((char)c)) c = 0xFFFD; // 対になっていないサロゲート
                    h = Step(h, 0xE0 | (c >> 12));
                }
                h = Step(h, 0x80 | ((c >> 6) & 0x3F));
                h = Step(h, 0x80 | (c & 0x3F));
            }
            return new NeziaLogicalId(h);
        }

        private static uint Step(uint hash, uint b) => unchecked((hash ^ b) * 0x01000193);

        public bool Equals(NeziaLogicalId other) => Value == other.Value;
        public override bool Equals(object obj) => obj is NeziaLogicalId o && Equals(o);
        public override int GetHashCode() => unchecked((int)Value);
        public override string ToString() => $"0x{Value:x8}";
        public static bool operator ==(NeziaLogicalId a, NeziaLogicalId b) => a.Equals(b);
        public static bool operator !=(NeziaLogicalId a, NeziaLogicalId b) => !a.Equals(b);
    }
}
