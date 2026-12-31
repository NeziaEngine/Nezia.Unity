# Changelog

本パッケージのすべての注目すべき変更はこのファイルに記載されます。

形式は [Keep a Changelog](https://keepachangelog.com/ja/1.1.0/) に準拠し、
バージョニングは [Semantic Versioning](https://semver.org/lang/ja/) に従います。

## [Unreleased]

## [0.4.0] - 2027-01-01

### Added

- **ゲームパラメータ (`NeziaGameParameter`)** — 速度や体力などのゲームの値で、音をなめらかに動かす。
  `Create > Nezia > Game Parameter` で作り、`NeziaEngine.SetParameter(parameter, value, gameObject)` で
  値を書く (名前でも呼べる)。GameObject を省略すると全体の値になり、GameObject の値があればそちらを優先する。
  鳴っている音にも効く。値の動く速さは Rise / Fall Seconds で決める。
  - サウンド (`NeziaAudioClip` / `NeziaRandomContainer`) の `Parameters` で、音量・ピッチ・Low Pass に
    カーブでつなぐ (1 つの Clip に 4 件まで)。`NeziaAudioSource` では `useClipDefaults = true` のときに効く。
    Low Pass を使うと、ステレオの素材はモノラルで鳴る。
  - `NeziaMixerAsset` の Inspector で、バスの音量とエフェクトの項目につなぐ (全バスの合計で 64 件まで)。
    バスは全体の値だけを使う。
  - Source を `Distance` / `Direction` にすると、リスナーからの距離 (m) / 向き (度) をエンジンが求める
    (サウンドだけ)。
  - Inspector の試聴に、つないだパラメータのスライダーが出る。動かすと、鳴っている音にすぐ効く。
    距離・向きもスライダーで試せる。
- **意図マクロ (`Macros`)** — 「こもり」「電話越し」「距離感」と強さ (0〜1) を選ぶだけで、エフェクトの設定を作る。
  サウンドの Inspector (音声ファイルは import の設定) と、`NeziaMixerAsset` の Inspector のバスに `Macros` 欄を追加。
  - 保存されるのは計算した後の普通のエフェクトなので、ゲームの負荷とメモリは手で組んだときと同じ。マクロの種類と強さは
    エディタだけが持ち、ビルドには入らない。
  - 「展開」を押すと普通のエフェクトになり、数値を直接編集できる。音は変わらない。
  - バスでは、強さをゲームパラメータにつなげる。「距離感」は残響を使うので、バスだけで選べる。
- **ゲームパラメータの数の設定** — `NeziaSettings` の Engine Config 上書きに `Max Game Parameters` (既定 128)・
  `Max Parameter Overrides` (同 512)・`Max Parameter Voices` (同 256) を追加。
- **非同期ロード (`LoadAsync`)** — `NeziaAudioClip`・各 Container・`NeziaEventAsset` を、ゲームを止めずに先に読み込む。
  `await clip.LoadAsync()` が `true` を返したら、すぐ鳴らせる。呼ばなければ、これまでどおり最初の再生で読む。
  - `CreateFromBytes` のクリップと、圧縮しない設定で import した音は、専用のスレッドで読む。import した圧縮済みの音は、
    フレームごとに少しずつ (約 1 ms まで) 読む。
  - 専用のスレッドで読んでいる途中に鳴らすと、読み終わるまで待ってから鳴る。Editor と開発ビルドでは警告を出す。
  - `NeziaBuffer` にも `LoadFromBytesAsync` / `LoadFromFileAsync` / `LoadFromAudioClipAsync` を追加。
  - `NeziaAudioClip.LoadFromBytesAsync(request.downloadHandler.nativeData)` で、`byte[]` を作らずにダウンロードした音声を
    クリップにできる (`NeziaBuffer` でも使える)。コピーしないので、読み終わるまで元のデータを解放しないこと。

### Changed

- **Random Container の試聴** で、Container の 3D・優先度・エフェクト・Send も反映するようにした。これまでは音量・ピッチ・
  ループ・出力バスだけだった。
- **`NeziaAudioClip.CreateFromBytes` のクリップが、読み込み後に元の `byte[]` を持ち続けない** ようにした (ビルドのみ)。
  呼び出し側も参照を手放せば、GC で回収される。
  C# のヒープ自体を広げたくないときは、`LoadFromBytesAsync(nativeData)` を使う。
- **音量などの変更が、オーディオの処理 1 回分 (数〜二十数ミリ秒) をかけてなめらかに反映される** ようにした。音量・ミュート・
  Send の量・3D の移動と、Reverb / Compressor / Limiter の設定に効く。鳴り始めは最初から目標の音量で鳴る。
- いまの値では音を変えないエフェクト (20 kHz 以上の Low Pass、0 dB の EQ など) の計算を省くようにした。
  High Pass を 20 Hz 以下にして直流を取り除いていた場合は効かなくなるので、20 Hz より上にする。
- サウンドコーンやゲームパラメータの Low Pass でこもらせる音が多いとき、まとめて計算して負荷を減らすようにした。
- 音声の圧縮の選択肢「小さい」を **「容量優先」** に改名した。保存済みの設定はそのまま使え、再 import も起きない。

### Fixed

- **鳴っている音のアセットを Addressables / AssetBundle で解放すると、ループ・一時停止・予約中の再生が残り続け、
  次に読み込んだ別の音を鳴らすことがあった** 不具合を修正。解放すると、すぐに終わる。
- 音量・Send・エフェクトの音量を動かしたときに、段差のノイズが出ていた不具合を修正。
- **鳴っている最中に Low Pass / High Pass / EQ の設定を一気に変えると、「プツッ」と大きなノイズが出ることがあった** 不具合を修正。
- エフェクトのオン・オフを切り替えたときのノイズと、Reverb をオンに戻すと止める前の残響が鳴る不具合を修正。
- 距離減衰カーブを使う音を大量に外すと、直後の再生が遅れることがあった不具合を修正。
- Unity Hub から起動した Editor で、`nezia-cli` から受け取った日本語 (試聴のエラーなど) が `???` になる不具合を修正。
- **サウンドの Low Pass / High Pass が、試聴では掛からなかった** 不具合を修正。Inspector から足したエフェクトは、
  ゲームでは掛かるのに試聴では飛ばしていた。
- **Mixer の Inspector でエフェクトの数値・Enabled・Position を変えても、Play Mode の音に反映されなかった** 不具合を修正。
  ほかの編集と同じく、次に音を鳴らしたときなどに反映される。
- **エフェクトの並べ替えや削除で、sidechain の Send が別のエフェクトを指すことがあった** 不具合を修正
  (同じ Mixer の Send だけ。サウンドの Send と Snapshot は、これまでどおり番号で指す)。
- **Play Mode 中にスクリプトが再コンパイルされると、音が出なくなり、古いエンジンが裏で動き続ける** 不具合を修正。
  再コンパイルの前にエンジンを止め、終わったら自動で起動し直す。鳴っていた音と、`SetParameter` / `SetSwitch` で
  書いた値は戻らないので、必要なら `OnEnable` で鳴らし直す。`MasterVolume` は引き継ぐ。

## [0.3.0] - 2026-12-30

### Added

- **Event (`NeziaEventAsset`) と `NeziaEngine.PostEvent`** — nezia-core 0.3.x の Event 層に対応。
  Event はアクション (Play / Stop / Pause / Resume / Seek / ApplySnapshot / Notify / PostEvent) の
  リストで、`Create > Nezia > Event` で作る。`NeziaEngine.PostEvent(eventAsset, gameObject)` で呼ぶと
  その GameObject の位置で鳴り、GameObject を無効化 / 破棄すると止まる。GameObject を省略すると
  位置を持たない音になる。戻り値の `NeziaPlaying` でその再生だけを停止・一時停止できる。
  `Notify` アクションは `NeziaEngine.UserNotified` に届く。
- **名前での呼び出し** — `NeziaEngine.PostEvent("sfx/explosion", gameObject)`。Event とサウンド
  (`NeziaAudioClip` / `NeziaRandomContainer`) のどちらの名前でもよい。名前は各アセットの
  `Logical Name` (音声ファイルは importer の設定) で、空ならアセット名。大文字小文字は区別しない。
  呼べるのは読み込み済みのアセットだけで、見つからなければ開発ビルドで警告を出す。
  名前の重複は、明示した名前なら import 時に、すべての名前は
  `Tools > Nezia > Check Logical Names` で検査できる。
- **Switch Container (`NeziaSwitchContainer`)** — `NeziaSwitchGroup` の値で鳴らすサウンドを選ぶ。
  値は `NeziaEngine.SetSwitch(group, "Stone", gameObject)` で変え、GameObject を省略すると全体の値になる。
  GameObject の値は、その GameObject の Event と `NeziaAudioSource` の両方に効く (4 つの Group まで)。
  選ぶのは再生した時点で、鳴っている音は切り替わらない。
- **Sequence Container (`NeziaSequenceContainer`)** — `Step` は再生するたびに次の子を 1 つ、
  `Continuous` は 1 回の再生で子を順に続けて鳴らす。つなぎ目はすき間なし・無音・クロスフェードから選べ、
  サンプル単位で正確。ループする子を最後に置くと、イントロ → ループの BGM になる。
  同時に再生できる数は `NeziaSettings` の Engine Config 上書き (`Max Sequences`、既定 64) で変えられる。
- Switch / Sequence Container の子には、ほかの Container も指定できる。音量・出力先・3D などは子の設定で
  鳴らす。Inspector での試聴には未対応。
- **サウンドコーン (`NeziaCone`)** — `NeziaSoundAsset` の `Cone` をオンにすると、GameObject の前方では
  普通に、後ろへ回るほど小さく、こもって聞こえる。3D の音で、`NeziaAudioSource` は `useClipDefaults = true`
  のときに効く (互換モードの挙動は変わらない)。こもりを使うと、ステレオの素材はモノラルで鳴る。
  同時に使えるのは既定で 512 ボイスで、`NeziaSettings` の Engine Config 上書き (`Max Filtered Voices`) で
  変えられる。超えた分はコーンなしで鳴り、開発ビルドで警告を 1 回出す。Inspector での試聴には効かない。
- **音声ファイルの鳴り方の編集** — `.wav` / `.ogg` / `.flac` / `.mp3` を選ぶと、Inspector の import 設定で
  音量・ピッチ・ループ・出力バス・3D・コーン・優先度・エフェクト・Send を編集できる。Apply で反映され、
  `.meta` に保存される。複数選択でまとめて編集できる。これまでは import したアセットが読み取り専用で、
  変えられなかった。既存のファイルは既定値のままで、鳴り方は変わらない。
- **バス・Reverb・Compressor の数の設定** — `NeziaSettings` の Engine Config 上書きに `Max Buses`
  (マスターを含む、1〜64)・`Max Reverbs`・`Max Compressors` (0〜256) を追加。起動時にこの数だけメモリを
  確保する (バス 1 本 約 33 KB、Reverb 1 個 約 102 KB、Compressor 1 個 約 33 KB)。
- **エフェクトの種類の選択** — サウンドの `Effects` で、Low Pass / High Pass を Inspector から選べる
  (音声ファイルと Container のどちらも)。
- **音声ファイルの圧縮** — `Project Settings > Nezia` で選ぶと、import のときに NEZIA の圧縮形式に変換し、
  音声のメモリを減らす (16bit の約 1/2・約 1/3・1/4 の 3 段階)。プラットフォームごとに変えられ、
  選ばなかった音質のデータはビルドに入らない。設定を変えると、対象の音声だけを import し直す。
  元のファイルが大きい WAV / FLAC で効果が大きく、MP3 / Ogg では小さい。
  **既定は「高音質」** で、既存の音声も更新時に import し直される。ミキサーの CPU 負荷は増える。
  「しない」を選ぶと、今までどおり 16bit で鳴る。実行時に読み込む音声 (`CreateFromBytes` /
  `NeziaBuffer`) も圧縮して持つ。MP3 / Ogg は元のファイルより大きくなるので、ビルドサイズは増える。
  9 チャンネル以上のファイルは圧縮しない。Inspector での試聴も同じ圧縮で鳴る
  (長い音をストリーミングで試聴するときを除く)。設定は `ProjectSettings/NeziaAudioImport.asset` に
  保存されるので、バージョン管理に含める。
- プロファイラの Sources に `Layers` を追加。圧縮した音声の、上の層を足している割合を表示する
  (小さい音では、聞こえない層を自動で省く)。
- **エミッター対応** — nezia-core 0.3.x のエミッター (音を出す主体) に追従。
  `NeziaAudioSource` は最初の再生でエミッターを 1 つ取得し、無効化 (`OnDisable`) で破棄する。
  位置・速度・向きはボイスごとではなくエミッター (= GameObject) ごとに 1 回だけ送るので、
  1 つの Source で複数の音を鳴らしても位置更新は 1 回で済む。エミッター数の上限
  (既定 1024) に達した場合は、位置なし (グローバルエミッター) で鳴らして警告を 1 回出す。
- spawn より先にエミッターの位置を書くようにしたので、3D 音の最初のコールバックが
  原点で鳴ることがなくなった。
- 向き (`transform.forward`) もネイティブへ送るようにした (サウンドコーンで使う)。

- **`NeziaAudioSource.PlayScheduled(double time)` / `PlayDelayed(float delay)`** (IP-7) —
  サンプル単位で正確な予約再生。時計は `NeziaEngine.DspTime` (NEZIA の DSP 時計) で、
  Unity の `AudioSettings.dspTime` とは別。既存コードの `AudioSettings.dspTime + x` は
  `NeziaEngine.DspTime + x` に置き換える。過去の時刻は即時再生。`PlayDelayed` は
  0.1.0 で省略していたが、予約再生の経路ができたので追加した。

### Changed

- **対応する Unity を 6 (6000.0) 以降にした** (これまでは 2022.3 以降)。
- **import した音声を 2 重に持たないようにした** — ビルドでは、ネイティブ側へ読み込んだ時点で、アセットが
  持つ元のデータを解放する。元のデータは `byte[]` ではなく、クリップに付属する隠れた `TextAsset` で持つ。
  大きな音声で C# のヒープが広がったまま戻らないこともなくなる。更新時に音声はすべて import し直される。
  読み込んだ後のクリップを `Object.Instantiate` で複製しても、複製は鳴らない (元のクリップを使う)。
- **バス・Reverb・Compressor の既定の上限を 64 / 16 / 16 から 32 / 4 / 4 に変更** — 起動時のメモリを
  減らすため。全 Mixer の合計がこれを超えるプロジェクトは、`Project Settings > Nezia` で増やす。
  超えた分は警告を出して飛ばす (作れなかったバスの音はマスターへ出る)。
- エディタプレビューが nezia-cli の `play` の出力キー `"playing"` を読むようにした
  (nezia-core 10-3 で `"source"` から改名。Playing のハンドルを返す)。
- **エンジンを非同期モードで起動** — nezia-core 0.3.x の制御スレッド (9a-3) を使う。
  Event の展開・サウンドオブジェクトの解決・通知の処理 (ボイスのスロット回収など) は NEZIA の
  制御スレッドが行い、メインスレッドの API 呼び出しは要求を積むだけになる。`LateUpdate` の最後の
  通知の取り出しで制御スレッドを起こすので、同じフレームの `Play()` はそのフレームのうちに送られる。
  停止・一時停止・位置の反映が次のオーディオコールバックであることは変わらない。
  `NeziaSettings` の Engine Config 上書きを使わない場合も `nezia_engine_new_with_config` で起動する。

- **再生のハンドルをボイスから Playing に変更** — nezia-core 0.3.x の Event 層 (9d) に追従。
  `nezia_sound_play` が返す Playing を保持し、音量・ピッチ・ループ・優先度・Doppler・位置 (`time`)・
  一時停止・停止・カスタム減衰カーブ・エフェクトの追加 (`AddEffect`) を `nezia_playing_*` で行う。
  `AudioSource` 互換の挙動 (互換モードの「Source の値が最終値」を含む) は変わらない。
- **再生終了の受け取りを通知の振り分けに変更** — ネイティブの終了コールバック (関数ポインタ +
  GCHandle トークン) を廃止し、`NeziaEnginePump` がフレーム末尾に通知を取り出して、
  終わった Playing (`EVENT_ENDED`) をその `NeziaAudioSource` に知らせる。ループ再生や
  `NeziaEngine.StopAll` / エミッターの破棄で終わった場合も `isPlaying` が false に戻るようになった。
  通知の受け取り配列と Playing → Source の表は使い回し、毎フレームの確保はない。
- `NeziaAudioSource.StopMany` は作業用の配列を使い回すようにした (呼ぶたびに確保しない)。
- プロファイラの行 → GameObject の逆引きを Playing の index で行う。
- `NeziaSend` の内部ラッパーを `AddPlayingToBus` / `AddPlayingToCompressor` に変更。

### Fixed

- 使われなくなった音が、シーンを切り替えても (`Resources.UnloadUnusedAssets` でも) メモリから外れないことが
  あった。読み込んだだけで直接鳴らしていない音 (Container の子を含む) と、Switch Group を使って鳴らした
  Container・音・Mixer が対象。どこからも参照していないアセットは外れるので、名前だけで呼ぶ場合は、
  使う間そのアセットへの参照を持っておくこと。
- `AssetBundle.Unload(true)` / `UnloadAsync(true)` で外したアセット (Addressables の解放も同じ) が、
  音声データ・バス・Event などをエンジンに残していた。読み込み直すたびにメモリが増え、やがてバスも
  作れなくなった。この外し方では Unity が `OnDisable` を呼ばないため、消えたアセットをエンジン側で見つけて
  片付けるようにした。片付くのは数フレーム以内で、鳴っている音はそのまま鳴り続ける。
- import で圧縮した音声が、「高音質」や「中」を選んでも、いちばん粗い層だけで鳴っていた。import で選んだ層を
  すべて読み込むようにした。その分、「高音質」と「中」の音声が使うメモリは増える。
- `NeziaMixerAsset` / `NeziaBusMap` がメモリから外れても、作ったバスがエンジンに残っていた。シーンを切り替えて
  読み込み直すたびに増え、上限に達すると新しいバスを作れなくなった (ビルドしたゲームでも起きる)。外れたときに
  破棄するようにした。スクリプトから Mixer のバスを使い続ける場合は、Mixer への参照を持っておくこと。
- Play Mode 中に Mixer を Inspector で編集すると、古いバスが残り、編集を繰り返すと上限に達して新しいバスを
  作れなくなっていた。作ってあるバスに変更点だけを反映するようにした。鳴っている音にも、その Mixer が次に
  使われたときに反映される。Play Mode 中に消したバスの音はマスターへ出る。
- 音が鳴り終わった直後に `NeziaAudioSource` の `pitch` / `volume` / `mute` / `loop` / `priority` /
  `dopplerLevel` / `time` を変えたり、`Pause` / `UnPause` / `SetAttenuationCurve` を呼んだりすると、
  例外 (`InvalidHandle`) になることがあった。終わった再生には何もしないようにした。変えた値は次の再生から効く。
- `NeziaAudioSource.StopMany` に鳴り終わった Source が混ざっていると、止めた Source の一部が
  そのフレームの間 `isPlaying` のままになっていた。
- `NeziaRandomContainer` の子に、ほかの Container (Random / Switch / Sequence) を入れると、警告を出して
  飛ばしていた。鳴らせるようにした。子の Container は、それ自身の設定 (音量・出力バス・3D など) で鳴る。
  Inspector での試聴には未対応。
- 音声アセットの Inspector を表示した直後に Editor を終了すると、クラッシュすることがあった
  (batchmode のテストでは、合格しても失敗扱いになる)。
