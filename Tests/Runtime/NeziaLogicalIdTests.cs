using System.Text;
using NUnit.Framework;

namespace Nezia.Unity.Tests
{
    public sealed class NeziaLogicalIdTests
    {
        // nezia-core の testdata/logical_id_vectors.tsv と同じ値 (Rust / Go と共通)。
        [TestCase("", 0x811c9dc5u)]
        [TestCase("a", 0xe40c292cu)]
        [TestCase("A", 0xe40c292cu)]
        [TestCase("sfx/explosion", 0xa394ce04u)]
        [TestCase("SFX/Explosion", 0xa394ce04u)]
        [TestCase("MasterBus", 0xf72f9223u)]
        [TestCase("bgm/title_01", 0x5dde3efeu)]
        [TestCase("play footstep", 0xc47cd337u)]
        [TestCase("爆発", 0xcfb72aaeu)]
        [TestCase("SE/爆発", 0xcdc605fdu)]
        [TestCase("É", 0x3e9e1b21u)]
        [TestCase("[@Z`{", 0xc57e275du)]
        public void MatchesCoreVectors(string name, uint expected)
            => Assert.AreEqual(expected, NeziaLogicalId.FromName(name).Value);

        // 確保なしの UTF-8 変換が、標準の変換と同じバイト列をハッシュしていること。
        [TestCase("🎵 bgm")]
        [TestCase("a\uD83Cb")] // 対になっていないサロゲート
        [TestCase("\uDFB5")]
        [TestCase("ß€\u07FF\u0800\uFFFF")]
        public void HashesUtf8Bytes(string name)
        {
            uint h = 0x811c9dc5;
            foreach (byte b in Encoding.UTF8.GetBytes(name))
                h = unchecked((h ^ (b >= 'A' && b <= 'Z' ? b + 32u : b)) * 0x01000193);
            Assert.AreEqual(h, NeziaLogicalId.FromName(name).Value);
        }
    }
}
