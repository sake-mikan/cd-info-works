# 通信とローカル保存

CD Info Worksは、曲情報の検索、照合、エンコーダーの取得に必要なときにネットワークを使います。音声ファイルや埋め込み画像を検索サービスへアップロードする機能はありません。

| 接続先 | 送る情報 |
| --- | --- |
| MusicBrainz | MusicBrainz Disc ID、詳しい情報を取得する際のリリースID。ジャケット検索では入力したアルバム名とアーティスト名。User-Agentにはアプリ名・バージョンと開発元のお問い合わせURL `https://cdinfo-master.com/contact/` を含めます。 |
| freedb 日本語 | freedb Disc ID、曲数、曲の開始位置、ディスク長、データ取得に必要な分類名。固定の識別情報（`anonymous`、`localhost`、アプリ名とバージョン）を使います。この接続はHTTPです。 |
| CD Info Master | MusicBrainz Disc ID、順番どおりの曲長。検索に使える場合はJANと規格品番も送ります。 |
| Cover Art Archive / Internet Archive | MusicBrainzのリリースIDで表ジャケットを取得します。 |
| AccurateRip（対応版のみ） | ディスク構成から計算した検索用ID。トラックのCRCは端末内で照合します。補正値の自動取得では、ドライブ名を送らずに補正値一覧をダウンロードします（起動中に最大1回）。User-AgentにはMusicBrainzと同じく、アプリ名・バージョンと開発元のお問い合わせURLを含めます。 |
| GitHub / GyanのFFmpeg配布先 | FFmpegが見つからない場合、サイズと保存先を表示して確認し、同意したときだけWindows向けの決まった版をダウンロードします。 |
| Google 画像検索 | ボタンを押したときに既定のブラウザーを開き、入力したアルバム名とアーティスト名を検索語として渡します。 |

ネット検索を控えたいときは、「設定」→「CDDB設定」で取得元ごとの自動検索をオフにできます。対応版では保存後の自動照合も切り替えられます。ドライブ補正値の照会は別に動くため、すべての通信を避けたい場合はネットワークを切ってください。FFmpegは確認画面でキャンセルすればダウンロードしません。手元のffmpeg.exeは「エンコーダ設定」で指定できます。`-no-accuraterip.zip` の版はAccurateRipへ接続しません。Test & CopyとPCMのSHA-256計算は端末内で完結します。

各種設定はWindowsの `%LOCALAPPDATA%\CDInfoWorks` に保存されます。Playerの `.cdb`／`cdplayer.ini` と、Music Center for PCで保存したファイルのタグは、パソコン内のファイルを読み取ります。取り込み時のタグやジャケット、選択履歴、オプションの検証ログもローカルに保存します。Music Center側の元ファイルをごみ箱へ移せるのは、取り込み後に確認画面で選んだときだけです。

サービスの利用条件、画像やカタログ情報の扱いは [外部依存ライセンス台帳](THIRD-PARTY-NOTICES.md) を参照してください。
