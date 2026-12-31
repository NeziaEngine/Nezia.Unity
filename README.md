# Nezia Sound Engine (jp.nezia.unity)

Unity 向けの次世代サウンドエンジン統合層。`AudioSource` 互換 API を保ちつつ、
Wwise / FMOD のような **Clip-centric authoring**（鳴り方は Clip が決め、Source は
『いつ・どこで』だけ）を Inspector とプレハブだけで成立させることを目指す。

## インストール

### Package Manager から（ローカルパッケージ）

`Packages/manifest.json` に以下を追加:

```json
{
  "dependencies": {
    "jp.nezia.unity": "https://github.com/NeziaEngine/Nezia.Unity.git"
  }
}
```

または Unity Package Manager の **"Add package from disk..."** から
`jp.nezia.unity/package.json` を指定。

### 動作要件

- Unity **6 (6000.0)** 以降
- `com.unity.burst` 1.8.13 / `com.unity.collections` 2.4.0（自動で解決される）

### 初回セットアップ

導入後、`Assets/Settings/NeziaSettings.asset` と既定の `NeziaMixerAsset` が自動生成される。
`Project Settings > Nezia` または Project ビューで Mixer Asset を開けば、
バスツリー / Effect chain / Send 配線を Inspector から編集できる。

### サンプルのインポート

Package Manager の **Samples** タブから `Clip-centric Basics` を取り込むと、
最小コード例（`SimpleClipPlayback` / `VolumePitchScaling` / `SourceOverrideExample`）が
プロジェクトに展開される。

## Nezia の強み

### 1. 音をたくさん鳴らしても、重くなりにくい

Nezia 本体（[`nezia-core`](https://github.com/NeziaEngine/nezia-core)）は Rust で書いたサウンドエンジン。
鳴らす音を増やすと重くはなるが、**増え方が Unity 標準オーディオより小さい**。
255 音を同時に鳴らしたとき、アプリ全体の CPU 時間は Unity 標準より 22〜28% 少なかった。
条件と全部の数値、**Unity 標準のほうが良かった項目**は [`docs~/performance.md`](docs~/performance.md) にある。

![音を増やしたときの CPU 時間](docs~/images/performance_cpu.png)

**音声は、独自の「層つき ADPCM」で圧縮したままメモリに置く。** 層をどこまで残すかで、
音質とメモリのどちらを優先するかを選べる（`Project Settings > Nezia` の **音声ファイルの圧縮**。
プラットフォームごとに変えられる）。

実際のゲームの 26 音（圧縮なしで 47.3 MB）を読み込み、255 音を同時に鳴らしたときのメモリ:

| | 形式 | 1 サンプルあたり | 音声データ | エンジン自体 | 合計 |
|---|---|---:|---:|---:|---:|
| **Nezia** | 層つき ADPCM・高音質（既定） | 7.5 bit | 23.3 MB | 4.4 MB | 約 28 MB |
| | 層つき ADPCM・容量優先 | 4 bit | 11.9 MB | 4.4 MB | 約 16 MB |
| **Unity 標準** | PCM（圧縮なし） | 16 bit | 47.5 MB | 4.2 MB | 約 52 MB |
| | ADPCM | 約 4.6 bit | 13.6 MB | 4.2 MB | 約 18 MB |
| | Vorbis（品質 100） | 約 4.2 bit（今回の音源） | 12.4 MB | 4.2 MB | 約 17 MB |

既定の「高音質」は、音質のために Unity 標準の ADPCM や Vorbis より多くのメモリを使う。
減らしたいときは「容量優先」を選ぶ。

**エンジン自体のメモリは、扱う音を増やしても増えにくい。** 管理できる音の上限が 512 なら
Unity 標準と同じくらいで、上限を上げるほど差が開く。作業用のメモリは、設定した上限に合わせて起動時にまとめて確保する。

| 管理できる音の上限 | Nezia | Unity 標準 |
|---|---:|---:|
| 512 | 4.4 MB | 4.2 MB |
| 約 4,096 | 5.8 MB | 約 10 MB |

初期設定のままだと、Nezia は上限が 4,096、Unity 標準は 512 なので、Nezia のほうが多い（6.0 MB と 4.0 MB）。
上限は `Project Settings > Nezia` で変えられる。

### 2. Clip-centric authoring — 鳴り方は Clip、Source は『いつ・どこで』

Unity 標準の `AudioSource` は volume / spatialBlend / outputAudioMixerGroup などの
音響パラメータを **インスタンス側に持つ** ため、同じ音でも鳴らす場所ごとに挙動が
ばらつき、Bus ルーティングや Snapshot との整合が取りにくい。Nezia は責務を二層化する:

| レイヤ | 持つもの | 例 |
|---|---|---|
| **Clip / SoundAsset**（鳴り方） | volume / pitch / loop / outputBus / spatial / attenuationCurve / doppler / cone / priority / effect chain / send routing | 「足音は 3D・SFX Bus・priority 192」 |
| **Source**（トリガとインスタンス） | 再生対象アセット参照 / playOnAwake / mute / volumeScale / pitchScale / position | 「このオブジェクトは playOnAwake、音量を 0.5 倍」 |

「全足音の最大距離だけ調整したい」「同じ Clip を別シーンで使い回したい」が Clip 1 つの編集で済む。

### 3. Wwise / FMOD 流の Mixer authoring を Inspector で完結

`NeziaMixerAsset` の Inspector ひとつで、バスツリー編集 / Bus ごとの Effect chain /
bus → bus の Send 配線 / Compressor sidechain（ducking）まで完結する。
Snapshot・Random / Switch / Sequence Container・AttenuationCurve もすべて ScriptableObject 化されており、
コードでの初期化スクリプトなしで Inspector とプレハブだけでサウンドデザインが組める。
詳細は [`docs~/mixer-authoring.md`](docs~/mixer-authoring.md)。

### 4. AudioSource ドロップイン互換 + 移行ツール完備

`NeziaAudioSource` はそのまま `AudioSource` の置き換えとして使え、
`useClipDefaults=true` で Clip-centric モデルが有効になる
（`source.volume = 0.5f` は Clip 基準音量への乗算として動く、個別パラメータは
Override トグル / 直接代入でインスタンス側強制可能 — Cinemachine / HDRP Volume 風 UX）。
既存資産も `Tools > Nezia > Replace AudioSources With NeziaAudioSource` /
`Convert Selection to Clip-centric Mode` で挙動を完全保存したまま移行できる。

## 使い方

### クイックスタート

1. **Mixer Asset を確認 / 編集**
   `Assets/Settings/NeziaSettings.asset` と既定 Mixer は自動生成される。
   `Project Settings > Nezia` または Project ビューから `NeziaMixerAsset` を選択し、
   バス階層・Effect chain・Send 配線を Inspector で組む。
2. **Clip を取り込む**
   `.wav` / `.ogg` / `.flac` / `.mp3` を Project に D&D すると、自動で
   `NeziaAudioClip` として import される。
   既定では圧縮して取り込み、音声のメモリを減らす (WAV / FLAC で効果が大きい)。音質は
   `Project Settings > Nezia` の **音声ファイルの圧縮** で、プラットフォームごとに変えられる。
3. **Clip の音響設定を編集**
   音声ファイルを選び、Inspector の import 設定で volume / pitch / outputBus / spatial /
   effect chain / aux send を編集して **Apply** (複数選択でまとめて編集できる)。
   この設定が「鳴り方」の単一ソースになり、`.meta` に保存される。
4. **`NeziaAudioSource` を GameObject に追加**
   Clip を D&D し、`Use Clip Defaults` を **ON**。
5. **コードからは再生トリガだけ**
   鳴り方の調整はすべて Clip Inspector に戻して行う。

### コード例 — 最小再生

```csharp
using Nezia.Unity;

// 鳴り方は Clip 側で設定済み（volume / outputBus / 距離 / effect chain / send）。
// Source 側は「いつ・どこで・どのインスタンスで」だけを書く。
var src = gameObject.AddComponent<NeziaAudioSource>();
src.sound = footstepClip;       // NeziaAudioClip / 各種 Container
src.useClipDefaults = true;     // Clip-centric を有効化
src.volume = 0.5f;              // Clip 基準値への乗算 (scale) として効く
src.Play();
```

### コード例 — インスタンス側 override

```csharp
// この GameObject だけ完全 3D で鳴らしたい場合
src.spatialBlend = 1f;          // 直接代入で override flag が暗黙に立つ
src.outputBus = bossRoomBus;    // outputBus も Source 側強制
```

### コード例 — Event と名前での呼び出し

```csharp
// 名前で呼ぶ。Event (NeziaEventAsset) でも、サウンド (Clip / Container) でもよい。
// 名前は各アセットの Logical Name (空ならアセット名)。読み込み済みのアセットだけが対象。
NeziaEngine.PostEvent("Player_Jump", gameObject);

// アセットを直接渡す。戻り値で、この再生だけを止められる。
var playing = NeziaEngine.PostEvent(engineLoopEvent, gameObject);
playing.Stop(fadeSeconds: 0.5f);

// GameObject を省略すると、位置を持たない音 (UI・BGM など) になる。
NeziaEngine.PostEvent("ui/click");
```

### コード例 — Switch で音を選ぶ

```csharp
// この GameObject が鳴らす音だけの値。次の再生から効く。
NeziaEngine.SetSwitch(surfaceGroup, "Stone", gameObject);
NeziaEngine.PostEvent("Player_Footstep", gameObject);

// GameObject を省略すると全体の値になる (GameObject の値があれば、そちらを優先)。
NeziaEngine.SetSwitch(timeOfDayGroup, "Night");
```

Switch / Sequence Container は、音量・出力先・3D などを子のサウンドの設定で鳴らす。

### コード例 — ゲームパラメータで音を動かす

```csharp
// 鳴っている音にもなめらかに効く。何がどう変わるかは、Clip の Parameters のカーブで決める。
NeziaEngine.SetParameter(engineRpm, rpm, gameObject);

// GameObject を省略すると全体の値になる。バスの音量やエフェクトは、全体の値で動く。
NeziaEngine.SetParameter("Health", health);

// GameObject の値を消して、全体の値に戻す。
NeziaEngine.ClearParameter(engineRpm, gameObject);
```

鳴り方は Play Mode に入らなくても、Clip / Random Container の Inspector の試聴で、スライダーを動かして確かめられる。

### コード例 — 先に読み込んでおく

```csharp
// 最初の再生でゲームが止まらないように、先に読んでおく。Clip・Container・Event のどれでも使える。
await explosionEvent.LoadAsync();
NeziaEngine.PostEvent(explosionEvent, gameObject);

// ダウンロードした音声も、ゲームを止めずに読める。byte[] を作らないので、C# のヒープも広がらない。
using var request = UnityWebRequest.Get(url);
await request.SendWebRequest();
if (request.result == UnityWebRequest.Result.Success)
{
    // 読み終わるまで request を破棄しないこと (using と await なら守られる)。
    var clip = await NeziaAudioClip.LoadFromBytesAsync(request.downloadHandler.nativeData);
    if (clip != null) source.PlayOneShot(clip);
}

// すでに byte[] で持っているとき。
var fromBytes = NeziaAudioClip.CreateFromBytes(bytes);
if (await fromBytes.LoadAsync()) source.PlayOneShot(fromBytes);
```

終わる前に鳴らした場合は、読み終わるまで待ってから鳴る。途中でアセットが破棄されるか、エンジンが終了すると
`OperationCanceledException` になる。import した短い音はもともとほとんど止まらないので、効くのは
ダウンロードした音声と、多くの音をまとめて使い始める場面。

### コード例 — 一括停止

```csharp
// 同じ Clip / 同じ Bus に紐付くソースをまとめて停止
NeziaAudioSource.StopMany(footstepSources);
```

### よくあるパターン

- **足音などランダム再生**: `NeziaRandomContainer` を作り、Variant Clip を登録 →
  Source の `sound` にコンテナを D&D
- **床の材質などで音を切り替える**: `NeziaSwitchGroup` に値 (`Grass` / `Stone` …) を並べ、
  `NeziaSwitchContainer` に値ごとのサウンドを登録 → コードから `NeziaEngine.SetSwitch`
- **BGM のイントロ → ループ**: `NeziaSequenceContainer` にイントロとループの Clip を並べ、
  ループの Clip だけ `Loop` をオンにする (Source では `Use Clip Defaults` をオン)
- **向きのある音 (拡声器・キャラクターの声)**: 3D の Clip / Container の `Cone` をオンにする →
  GameObject の前方では普通に、後ろでは小さく、こもって聞こえる (Source では `Use Clip Defaults` をオン)
- **エンジン音や環境音をゲームの値で変える**: `NeziaGameParameter` を作り、Clip / Random Container の
  `Parameters` で音量・ピッチ・Low Pass につなぐ → コードから `NeziaEngine.SetParameter`
  (Source では `Use Clip Defaults` をオン)
- **体力が減ったら BGM をこもらせる**: Mixer の Inspector で、BGM バスの Low Pass の Cutoff に
  ゲームパラメータをつなぐ → コードから全体の値を書く
- **台詞を電話越しにする・音をこもらせる**: Clip の Inspector か Mixer のバスの `Macros` で、「電話越し」「こもり」などと
  強さを選ぶ → 必要なら「展開」して数値を直接編集
- **状況に応じた音場切替**: `NeziaSnapshotAsset` に Bus パラメータを保存し、
  コードから `Apply()` で滑らかに遷移
- **距離減衰の共有**: `NeziaAttenuationCurveAsset` を Clip 群で共有し、
  「全足音の最大距離」など 1 箇所で調整

### 関連ドキュメント

- Mixer authoring: [`docs~/mixer-authoring.md`](docs~/mixer-authoring.md)
- 移行ガイド: [`docs~/migration/clip-centric.md`](docs~/migration/clip-centric.md)
- ロードマップ: [`docs~/roadmap/integration-experience.md`](docs~/roadmap/integration-experience.md)
- 変更履歴: [`CHANGELOG.md`](CHANGELOG.md)

## パッケージ構成

- `Runtime/` — ランタイムコード (`Nezia.Unity` 名前空間)
- `Editor/` — エディタ拡張 (`Nezia.Unity.Editor` 名前空間)
- `Tests/Runtime/`, `Tests/Editor/` — テスト
- `Samples~/` — Package Manager から取り込めるサンプル
- `docs~/` — 設計ドキュメント・ロードマップ・移行ガイド
