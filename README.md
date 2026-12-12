# ActVoicevox v0.1.0

**Advanced Combat Tracker（ACT）の読み上げを、同じ PC で動く VOICEVOX に切り替える Windows 用プラグインです。** ACT に登録するのは `ActVoicevox.dll` だけです。ACT.Hojoring や FFXIV.Framework は必要ありません。

[ダウンロード](https://github.com/owatan/act-tts-voicevox/releases) · [設定](#設定) · [トラブルシューティング](#トラブルシューティング) · [更新履歴](CHANGELOG.md) · [BSD 3-Clause](LICENSE)

> [!WARNING]
> **FFXIV の利用規約について**
>
> 本プラグインは非公式です。FFXIV では[外部ツールの使用が禁止されており、アカウント停止などの処分を受ける可能性があります](https://jp.finalfantasyxiv.com/lodestone/topics/detail/33dc2350ac49e2155dbc0c76ed2cdd78262e2f39)。[スクウェア・エニックス アカウント規約第15条第26号](https://support.jp.square-enix.com/rule.php?id=450&tag=sqexaccount)および [FFXIV 公式サポート](https://support.jp.square-enix.com/faqarticle.php?id=5381&kid=68094&la=0)は、ユーティリティの作成・頒布も禁止事項に挙げています。本プロジェクトのライセンスは、FFXIV での使用や関連ツールの頒布についてスクウェア・エニックスの許諾を与えるものではありません。

## 初版で使える機能

- **初めて読む文**は、VOICEVOX から音声が届き次第、再生を始めます。
- **よく使う文**は起動時に合成できます。一度合成した音声はメモリから再生します。
- **話者・話速・音量**を ACT 内で変更し、その場で試聴できます。設定は自動保存されます。
- **VOICEVOX の自動起動**と **FFXIV の全滅時に ACT の戦闘計測を終了する機能**は、それぞれ個別に有効にできます。

対象は ACT の Custom Triggers など、ACT の TTS を呼び出す通知です。効果音や、ブラウザーなどが独自に再生する音声は変更しません。

## 動作環境

| 必要なもの | 用途 |
| --- | --- |
| Windows と .NET Framework 4.x | ACT の動作環境と Windows の既定の再生デバイスを使用 |
| [Advanced Combat Tracker](https://advancedcombattracker.com/download.php) | プラグインの読み込みと通知 |
| [VOICEVOX](https://voicevox.hiroshiba.jp/) またはローカルの [VOICEVOX Engine](https://github.com/VOICEVOX/voicevox_engine) | 音声合成。エディターの自動起動には `VOICEVOX.exe` が必要 |
| FFXIV_ACT_Plugin | 全滅検知を使う場合のみ必要 |

ACT 3.8.5.288 の型を使ったテスト用ホストと、VOICEVOX Engine 0.26.2 で検証しています。FFXIV と ACT を同時に起動した実戦環境での動作は未確認です。

## ダウンロードと導入

1. [GitHub Releases](https://github.com/owatan/act-tts-voicevox/releases) で **v0.1.0** の **Assets** から `ActVoicevox-v0.1.0.zip` をダウンロードし、任意のフォルダーに展開します。GitHub の **Source code** には DLL は含まれません。配布用 ZIP がない場合は[ソースからビルド](#ビルドとテスト)できます。
2. VOICEVOX を起動します。ACT から自動起動する場合は、手順 4 で設定できます。
3. ACT で、ACT.TTSYukkuri など同じ TTS を差し替えるプラグインを無効にします。**Plugins → Plugin Listing → Browse** で展開した `ActVoicevox.dll` を選び、**Add/Enable Plugin** を押します。
4. **Plugins → VOICEVOX** を開きます。必要に応じて「ACT 起動時に VOICEVOX を自動起動する」をオンにします。話者を選び、「準備完了」が表示されたら **適用中の声で試聴** を押します。

**無効にする場合**は Plugin Listing でチェックを外します。再生中と待機中の通知を取り消し、元の TTS に戻します。別のプラグインが後から TTS を差し替えた場合は、その変更を保持します。

## 設定

![VOICEVOX の設定画面。自動起動、戦闘計測、接続先、話者、話速、音量、事前合成と試聴の各項目](docs/settings.png)

*自動起動をオンにした設定例です。画像はテスト用ホストで表示例を描画したものです。*

| 項目 | 初期値 | 動作 |
| --- | --- | --- |
| 自動起動 | オフ | オンにした時点と、プラグイン読み込み時・音声再初期化時に起動を確認 |
| 戦闘計測 | オフ | FFXIV で全滅を検知したとき ACT に End Encounter を通知 |
| 接続先 | `127.0.0.1:50021` | ポート番号だけ変更可能 |
| 話者 / スタイル | ずんだもん / ノーマル（ID 3） | 「話者一覧を取得」で接続先から再取得 |
| 話速 / 音量 | 1.15 / 1.00 | 話速は 0.50～2.00、音量は 0.00～2.00 |
| ストリーミング合成 | オン | オフにすると通常合成を使用 |
| 合成に失敗したら元の TTS を使う | オン | 起動待ちや再生開始前の合成失敗時に元の TTS を呼び出す |
| 事前合成 | 散開、頭割り、全体攻撃 | 1 行に 1 件。前後の空白を除き、数字や句読点を含めて一致したときに再利用 |

チェックボックスと話者は変更時に保存します。文字や数値は最後の編集から約 0.5 秒後にまとめて保存します。試聴時は先に変更を反映します。「設定」欄で保存結果を確認できます。試聴用の文は保存しません。

戦闘計測とエラー時の設定だけを変更した場合は再生とキャッシュを維持します。音声を再初期化すると、再生中・待機中の通知を取り消してキャッシュを作り直します。

### VOICEVOX の自動起動

標準のインストール先を自動検出します。見つからない場合は **参照** から `VOICEVOX.exe` を選びます。エンジンが応答する場合やエディターが起動中の場合は、二重に起動しません。

接続を最長約 60 秒待ちます。起動待ちの通知はエラー時の設定に従い、元の TTS に渡すか読み飛ばします。ACT を終了しても VOICEVOX は開いたままです。

### 全滅時に戦闘を終了する（End Encounter）

FFXIV_ACT_Plugin のリアルタイムログを使います。次のいずれかを検知すると約 1 秒後に同じ戦闘が計測中かを確認し、ACT の `EndCombat(true)` を呼びます。

- **戦闘不能ログ**を受信した場合は、FFXIV_ACT_Plugin の公開 API で自分を含むパーティーの HP を確認します。全員の現在 HP が 0 で最大 HP が正の値のときに終了します。パーティーリスト取得済みなら ID の一致も確認します。未取得なら自分を含む 2 人以上の情報が必要です。
- **[Director のリセットログ](https://github.com/OverlayPlugin/cactbot/blob/main/docs/LogGuide.md)**（`40000005` または `4000000F`）を受信した場合は、HP 情報がなくても終了します。

過去ログのインポートは対象外です。通知後 10 秒間は重複を抑制します。パーティー情報が不足し、リセットログもない場合は検知できません。トリガーのリセットや全滅音の再生は行いません。

## 読み上げの仕組みと処理時間

起動時に話者を初期化し、登録した定型文を無音で合成します。準備中に通知が届いた場合は処理中の 1 件を終えた後、残りの事前合成を打ち切って通知を優先します。

未登録の文は `/audio_query` で読みを取得し、`/streaming_synthesis` に 0.20 秒単位の合成を要求します。届いた音声を順次 Windows に渡します。合成済みの音声は最大 256 件、合計 16 MiB までメモリに保持し、上限を超えると古いものから削除します。通知は受付順に再生し、待機が 5 件を超えると待機中の最も古い通知を破棄します。

### 測定例

同一 PC の VOICEVOX Engine 0.26.2（CPU モード）で、話者の初期化後に未キャッシュの文を各 1 回計測しました。初期化には別途約 1.3 秒かかりました。

| 読み上げ文 | 合成要求から最初の再生用データ取得まで | 全データ取得まで |
| --- | ---: | ---: |
| 散開 | 94 ms | 279 ms |
| 頭割り | 88 ms | 284 ms |
| 全体攻撃 | 87 ms | 425 ms |
| 右に移動 | 80 ms | 342 ms |

別の無音テストでは、「散開」の受付から最初の `waveOutWrite` が戻るまで、新規合成で 94 ms、待機のないキャッシュ利用で 1 ms 未満でした。設定画面の「状態」に表示する時間には待機時間が含まれます。実際に音が聞こえるまでの時間は、PC の負荷や出力デバイスによって変わります。

## トラブルシューティング

| 症状 | 確認すること |
| --- | --- |
| 話者が表示されない | VOICEVOX の起動とポート番号を確認し、「話者一覧を取得」を押します。 |
| 元の声で読み上げられる | 「状態」のエラーを確認します。接続エラー後の 2 秒間は未キャッシュの文で再接続を試みません。 |
| 音声が途切れる | ストリーミング合成をオフにして試します。API が HTTP 404 または 405 を返した場合は自動で通常合成に切り替わります。 |
| 試聴はできるが通知が変わらない | 通知元が ACT の TTS を使っているか確認します。他の TTS プラグインを停止し、「音声を再初期化」を押します。 |
| 辞書や出力先の変更が反映されない | VOICEVOX の辞書や Windows の既定の再生デバイスを変更した後、「音声を再初期化」を押します。 |

### ログと設定の取り扱い

プラグインが読み上げ文を送る先は同じ PC の `127.0.0.1` です。プラグインは合成音声をファイルに保存しません。ACT のデータフォルダーにある `Config\ActVoicevox.json` には起動ファイルのパスや事前合成の文が保存されます。エンジンのログには読み上げ文が含まれる場合があります。

[不具合の報告](https://github.com/owatan/act-tts-voicevox/issues)には、ACT・VOICEVOX・プラグインの各バージョンと再現手順を添えてください。ログや画面を共有する前に、個人名、キャラクター名、ユーザーフォルダー名などを取り除いてください。

## ビルドとテスト

Windows PowerShell と .NET Framework 4.x 付属の C# コンパイラを使います。NuGet や .NET SDK は不要です。リポジトリのルートで実行してください。

```powershell
$act = 'C:\path\to\Advanced Combat Tracker.exe'
.\build.ps1 -ActPath $act
.\build.ps1 -ActPath $act -Test
.\build.ps1 -ActPath $act -Test -EnginePort 50021 -AudioTest
.\build.ps1 -ActPath $act -Test -Package
```

- 公式 ACT ZIP を `.local\act\` に展開した場合は `-ActPath` を省略できます。出力先は `bin\ActVoicevox.dll` です。
- `-Test` は ACT の型を使ったテスト用ホストで、TTS の差し替え、設定保存、キャッシュ、全滅判定などを確認します。実際の ACT の設定は変更しません。
- `-EnginePort` は起動中のローカルエンジンで例文を合成します。`-AudioTest` は既定のデバイスに無音のデータを渡して再生と停止を検証します。
- `-Package` は DLL、ライセンス、第三者の著作権表示、ドキュメントを `bin\ActVoicevox-v0.1.0.zip` にまとめます。ACT 本体、VOICEVOX、音声モデルは含みません。

## ライセンスと再配布

ActVoicevox は [BSD 3-Clause License](LICENSE) で提供します。Copyright (c) 2026, owatan.

ACT の TTS 連携と戦闘終了処理の開発にあたり、[ACT.Hojoring](https://github.com/anoyetta/ACT.Hojoring) の ACT.TTSYukkuri と ACT.SpecialSpellTimer を参考にしました。原著作者の表示（Copyright (c) 2017, anoyetta）、再配布条件、免責条項の原文は [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt) に収録しています。

- ソースを再配布する場合は、著作権表示、ライセンス条件、免責条項を保持してください。
- バイナリを再配布する場合は、同梱の文書や資料にこれらの表示を含めてください。配布用 ZIP には `LICENSE` と `THIRD-PARTY-NOTICES.txt` が入っています。
- 事前の書面による許可なく、著作権者や貢献者の名前を派生製品の推奨や宣伝に使用することはできません。

## VOICEVOX クレジット

音声合成には [VOICEVOX](https://voicevox.hiroshiba.jp/) を使用します。初期設定の音声のクレジットは **VOICEVOX:ずんだもん** です。

動画や配信などで合成音声を使用する際は、実際に使用した話者に合わせてクレジットを表記し、[VOICEVOX ソフトウェア利用規約](https://voicevox.hiroshiba.jp/term/)と各音声ライブラリの利用規約を確認してください。[ずんだもんの案内](https://voicevox.hiroshiba.jp/product/zundamon/)と[クレジット表記の Q&A](https://voicevox.hiroshiba.jp/qa/)も参照できます。

## 免責事項

本プロジェクトは owatan が開発する非公式プラグインです。ACT、VOICEVOX、ACT.Hojoring の各開発者および株式会社スクウェア・エニックスによる公式の提供・推奨を受けたものではありません。動作や特定の用途への適合を保証しません。保証および責任の範囲については [LICENSE](LICENSE) を参照してください。
