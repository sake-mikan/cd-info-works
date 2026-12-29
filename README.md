# CD Info Works

CD Info Worksは、音楽CDの取り込み・再生、読み取り結果の照合、タグ編集をひとつのアプリで行える **Windows 11 x64** 向けソフトです。MusicBrainzなどの公開データを使って単体で動作します。CD Info Masterは、用途に応じて選べる曲情報の取得元のひとつです。

[ダウンロードと動作環境](#ダウンロードと動作環境) · [使い始めるには](#使い始めるには) · [English summary](#english-summary) · [CD Info Master Project](https://cdinfo-master.com/)

- **Test & CopyとPCMのSHA-256**で、曲ごとの読み取り結果を確認できます。AccurateRip v1／v2のデータベース照合と、ドライブの読取オフセットの自動取得にも対応しています。
- **複数の取得元から集めた曲情報**を見比べて、曲名やクレジットを項目ごとに選べます。
- **FLAC、ALAC、MP3、AAC-LC、WAV、WMA**で保存でき、WAVまたはFLACのCUEイメージも作成できます。
- **保存済みの音楽ファイル**のタグやジャケットを、音声を再エンコードせずに編集できます。
- **14の表示言語**に対応し、翻訳ファイルも追加できます。

## ダウンロードと動作環境

配布ファイルは2種類あります。どちらも中身は同じです。 [GitHub Releases](https://github.com/sake-mikan/cd-info-works/releases/latest)

- **インストーラー** `CDInfoWorks-<バージョン>-win-x64-setup.exe`：ウィザードでインストール先と初期設定（表示言語、保存先、曲情報の自動検索、更新の確認）を選べます。FFmpegのダウンロードもウィザードの中でまとめて行えます（追加タスクの画面でチェックを外せます）。スタートメニューに「CD Info Works」フォルダーができ、アプリの起動とアンインストールができます。「設定」→「アプリ」→「インストールされているアプリ」からもアンインストールできます。管理者権限は不要で、既定では `%LOCALAPPDATA%\Programs\CD Info Works` にインストールします。アンインストール時に、設定やダウンロードしたFFmpegも消すかを選べます（取り込んだ曲は消えません）。
- **ZIP** `CDInfoWorks-<バージョン>-win-x64.zip`：好きな場所に展開して使います。インストールは不要です。

同じページの `.sha256` でSHA-256を照合できます。インストーラーにはコード署名がないため、初回は Microsoft Defender SmartScreen の確認が出ることがあります（「詳細情報」→「実行」）。

- Windows 11 x64。.NETランタイムは配布ファイルに同梱しています。Linux（x64）とMacには、それぞれ[Linuxテスト版](#linuxテスト版)と[Macテスト版](#macテスト版)があります。
- 音楽CDの取り込み・再生には光学ドライブが必要です。
- 曲情報やジャケット、FFmpegの自動取得にはインターネット接続を使います。AccurateRip照合とドライブ補正値の取得でも通信します。

### Linuxテスト版

Linux（x64）向けのテスト版 `CDInfoWorks-1.3.0-linux-x64.tar.gz` を、[v1.3.0のページ](https://github.com/sake-mikan/cd-info-works/releases/tag/v1.3.0)で配布しています。展開して `./cd-info-works` を実行します。必要なものと使い方は[Linux版の説明（英語）](packaging/linux/README-Linux.md)にあります。

- 動作を確認したのは、WSL 2のUbuntu 24.04とUSB接続の光学ドライブ1台です。FLACとWAVの取り込み、曲情報の検索、AccurateRipの照合を確認しました。ほかのLinuxやドライブでは未確認です。
- ドライブを読む権限（多くの環境では `cdrom` グループ）が必要です。FLACなどで保存するには、FFmpegをパッケージ管理ソフトで入れてください。
- 再生、WMA Lossless、PlayerとMusic Center for PCとの連携は使えません。新しいバージョンは通知だけで、自動では更新しません。

### Macテスト版

macOS 14以降向けのテスト版を、[v1.3.0のページ](https://github.com/sake-mikan/cd-info-works/releases/tag/v1.3.0)で配布しています。Apple シリコンは `CDInfoWorks-1.3.0-macos-arm64.dmg`、Intel は `CDInfoWorks-1.3.0-macos-x64.dmg` です。開き方と必要なものは[Mac版の説明](packaging/macos/README-Mac.md)にあります。

- **実際のCDドライブでは、まだ一度も試していません。** GitHubのMacで、起動と、模擬ドライブからの取り込みを確認しました。
- Appleの署名と公証を受けていないため、初回は「システム設定」での許可が必要です。
- 試した結果を[Issue](https://github.com/sake-mikan/cd-info-works/issues/1)で教えてください。

## 使い始めるには

1. インストーラーで入れた場合は、スタートメニューから「CD Info Works」を開きます。ZIPの場合は、すべて展開して `CD Info Works.exe` を開きます。
2. 音楽CDを挿入します。CD情報が表示されないときは、ドライブを選んで「CD情報を読み取る」を押します。
3. 候補が見つかったら、候補リストで使う取得元にチェックを入れます。項目ごとの表記は、曲一覧や「アルバム詳細」で選べます。「ファイル名・タグの確認」で保存内容を確認できます。
4. 保存形式を選び、「リッピング開始」を押します。初回に指定した保存先は次回も使えます。

曲情報の自動検索は「設定」→「CDDB設定」で取得元ごとに切り替えられます。MusicBrainzは初期設定のまま検索できます。読取オフセット、Test & Copy、検証ログは「CD読取設定」にあります。保存後のAccurateRip自動照合も同じタブで設定できます。アプリ内の「ヘルプ」→「使い方」からも手順を確認できます。

### FFmpegの初回セットアップ

利用できるFFmpegが見つからない場合は、起動時にダウンロードサイズ（約109.5 MiB、保存後は約100.5 MiB）と配布元、保存先を表示し、ダウンロードしてよいか確認します。OKを押すと、GyanのFFmpeg 9.0.2 Essentials Build（GPLv3）をGitHub経由で取得します。キャンセルした場合は何もダウンロードしません。FFmpegがない間は起動のたびに確認しますが、「次回以降表示しない」をオンにすると起動時には表示しません。FFmpegが設定されていない状態でFLACなどの取り込みを始めると、FFmpegが必要なことを知らせ、ダウンロードするか確認します。WAVでの保存にFFmpegは不要です。設定を初期化すると、起動時の確認がまた表示されます。ダウンロードは途中でもキャンセルできます。SHA-256を確認し、既定では展開先の `tools\ffmpeg.exe` に保存します。配布元のライセンスも同じフォルダに保存します。 [外部依存と配布条件](docs/THIRD-PARTY-NOTICES.md#配布zipで使う外部ソフトウェア)

「エンコーダ設定」では自動取得先をユーザーデータフォルダに切り替えたり、手元のFFmpegを指定したりできます。MP3用には `lame.exe` や `lame_enc.dll` も指定できます。

### 新しいバージョンへの更新

起動時に、GitHubで新しいバージョンが公開されていないか確認します（1日1回まで）。見つかった場合は、変更内容とダウンロードサイズを表示します。「更新して再起動」を押すと、配布ZIPをダウンロードしてSHA-256を照合し、アプリを終了して新しいバージョンに置き換えてから再起動します。設定、自動取得したFFmpeg、追加した言語ファイルはそのまま残ります。置き換えに失敗した場合は元のファイルに戻し、元のバージョンで起動します。「後で」を選ぶと次回以降の起動時にまた確認し、「このバージョンをスキップ」を選ぶとさらに新しいバージョンが出るまで表示しません。

インストーラーで入れた場合は、新しいバージョンのインストーラーをダウンロードしてSHA-256を照合し、画面を出さずに実行してから再起動します。インストール先と設定はそのまま引き継ぎます。

「ヘルプ」→「更新を確認」でいつでも確認できます。起動時の確認は「設定」→「一般」でオフにできます。Program Filesなど書き込めない場所に置いている場合は、検証済みのZIPを「ダウンロード」フォルダに保存して表示するので、展開して入れ替えてください。自動更新は1.1.0から使えます。1.0.0をお使いの場合は、一度だけ手動で入れ替えてください。

### Music Center for PC・Player 2.4と併用する

- **Music Center for PC**で同じCDを取り込みます。CD Info WorksでCD情報を読み取ったあと、候補リストの「Music Centerのタグを読み込む…」で、そのCDの音声ファイルが入ったフォルダを選びます。タグと埋め込みジャケットを候補として確認できます。保存済みファイルへの転記には「タグ編集」の「Music Centerのタグをコピー…」を使います。 [ソニー公式ダウンロード](https://support.sony.jp/electronics/support/articles/MC4PC020001) · [タグ編集の使い方](docs/TAG-EDITOR.md)
- **Player 2.4**で同じCDの情報を保存します。CD Info Worksの「設定」→「CDDB設定」で「Player のローカルデータを自動取得」をオンにすると、CD情報の読み取り時に `.cdb` や `cdplayer.ini` を読み込みます。インストーラーは公式配布ページの「Player 2.4」欄にある「Installer」から入手できます。 [VUPlayer公式のPlayer 2.4配布ページ](https://www.vuplayer.com/legacy.html#player)

Music Center for PCのタグを使って取り込んだあと、元の音声ファイルをごみ箱へ移せる場合は確認画面を表示します。既定は「元ファイルを残す」です。「ごみ箱へ移す」を選んだときだけ、確認画面に表示されたファイルを移動します。

### 曲情報を送る（MusicBrainz・freedb 日本語・CD Info Master）

曲情報を選び終えたら、「メタデータ」メニューから各サービスへ送れます。候補どうしで値が異なる項目を先に選んでおくと、その項目も入力済みで送れます。送る内容は、送信前にすべて画面に表示します。送信先ごとの送信内容は [プライバシー情報](docs/PRIVACY.md) にあります。

**MusicBrainz に登録**（MusicBrainzのアカウントが必要です）

1. 「メタデータ」→「MusicBrainz に登録…」を選びます。
2. 新しいアルバムとして登録する場合は「新しいリリースとして登録」を押します。曲名などを入力した登録画面が既定のブラウザーで開きます。MusicBrainzに同じアルバムがすでにある場合は、「既存のリリースにディスクIDを追加」を押すと、このCDのディスクIDをそのアルバムに結び付けられます。
3. MusicBrainzにログインし、内容を確かめて送信します。MusicBrainzの編集は、ほかの利用者の確認を経て反映されます。アプリからMusicBrainzへ直接は送りません。

**freedb 日本語に送信**（メールアドレスが必要です）

1. 「メタデータ」→「freedb 日本語に送信…」を選びます。サーバーの登録内容を読み取り、送るテキスト（xmcd形式）と、上書きする版（Revision）を表示します。
2. 分類（misc、soundtrackなど）とメールアドレスを入れます。メールアドレスはこのPCの設定にだけ保存します。
3. 「テスト送信」を押すと、サーバーが受け付けられる内容かを確かめられます。登録内容は変わりません。
4. 「送信」を押し、確認画面でOKを押すと送信します。サーバーにある同じ分類・同じディスクIDの登録内容がすぐに上書きされ、元に戻せません。この接続はHTTPで、メールアドレスは暗号化されずに送られます。

**CD Info Master に投稿**

1. 「メタデータ」→「CD Info Master に投稿…」を選びます。アルバム名と全曲の曲名が必要です。空の項目があると、どの項目かを表示して送信できなくします。
2. 初回は投稿規約を確かめ、「投稿規約に同意する」にチェックを入れます。 [投稿規約](https://cdinfo-master.com/terms/submissions/)
3. 「新しいCDとして投稿」か「訂正として投稿」を選びます。CD Info Masterに登録済みのCDでは、訂正が選ばれた状態で開きます。必要なら運営者へのコメント（訂正の理由や出典など）を書きます。
4. 「ブラウザーで確認して送信」を押すと、既定のブラウザーで確認ページが開きます。表示に従ってロボットでないことを確かめると、アプリが自動で送信します。アプリに戻らない場合は、確認ページに表示されたチケットをアプリに貼り付けて「このチケットで送信」を押します。
5. 受け付けられると受付番号を表示します。投稿は運営者が確認してから反映されます。確認前に取り消したい場合は、受付番号を添えて [お問い合わせフォーム](https://cdinfo-master.com/contact/) から依頼できます。

受付の上限に達したときや、接続できなかったときは、投稿をこのPCに残します。同じCDで投稿画面を開き直すと、同じ投稿として送り直せます。

## 機能の詳細

### CDの読み取りと検証

- **ドライブ検出とCD再生**。起動時に読み取れる音楽CDを探します。ドライブの切り替え、一覧の更新、CDの取り出しができます。「ディスク情報」には曲ごとの開始・終了LBAとリードアウトを表示し、TOCをコピーできます。曲名をダブルクリックすると再生が始まり、シーク、一時停止、曲送り、シャッフル、リピート、音量調整、消音を操作できます。
- **再読み取りと補正**。読み取ったPCMをブロックごとに比べ、一致しない箇所はセクター単位でも読み直します。読取オフセットの手入力とPCMのバイト順反転に対応します。ドライブの補正値はAccurateRipの一覧から自動取得できます。ドライブに応じて、キャッシュ対策、C2エラー情報、重複区間を使った読み取り位置の補正、ディスクの先頭・終端付近の追加読み取りも選べます。
- **取り込み結果の検証**。Test & Copyでは音声を別々に読み取り、PCMのSHA-256を比較します。設定で検証ログをアルバムフォルダに保存し、後から確認できます。AccurateRipでは、保存後に自動または手動でv1／v2を照合し、曲ごとの結果、CRC、一致報告数を表示します。
- **CUEイメージとCD-Extra**。音声トラックを1本のWAVまたはFLACとCUEシートに保存できます。ドライブで読み取れたプリギャップや1曲目の前の隠し音声も含められます。CD-Extraでは、境界を確認できた先頭の音声セッションを取り込めます。

### 曲情報とジャケット

- **取得元の比較**。MusicBrainz、freedb 日本語、CD Info Masterの検索と、Player 2.4・Music Center for PCのローカルデータの読み込みに対応します。CD Info MasterではTOC一致を優先し、JAN・規格品番や曲数・曲順・曲長でも探せます。
- **項目ごとの選択と手入力**。曲名、アーティスト、作詞・作曲・編曲、ジャンル、発売情報、ソート用の読みを確認できます。「差分のみ」で値が異なる項目に絞り、同じ取得元を全曲に適用したり、多数決・優先順位の提案を使ったりできます。「候補リストの順で一括確定」は、まだ選んでいない項目を候補リストの上にある取得元から順に埋めます（例：Music Center のタグにない作曲者を MusicBrainz から、それにもない項目を CD Info Master から）。まとめて決めた値は「一括変更を元に戻す」で取り消せます。声優名の「CV.」は、有無を区別せずに照合し、保存するときは付けません（「設定」→「CDDB設定」で変えられます）。選択履歴はCDごとに保存できます。日本語設定では、対応するジャンル名を日本語で表示・保存します。
- **曲情報の送信**。確認した曲情報を、MusicBrainz（入力済みの登録画面をブラウザーで開く）、freedb 日本語、CD Info Master（運営者の確認後に反映）に送れます。送る内容は送信前にすべて画面に表示します。
- **ジャケット表示と埋め込み**。Cover Art Archiveの画像やMusic Center for PCの埋め込み画像をプレビューし、音楽ファイルへ埋め込めます。ブラウザーでの画像検索、JPEG／PNGの選択、ドラッグ＆ドロップ、クリップボードからの貼り付けにも対応します。

### 保存形式・ファイル名・進捗

- **形式ごとのエンコード設定**。FLAC、ALAC、MP3（LAME）、AAC-LC、WAV、WMA Standard、WMA Losslessへ直接取り込めます。保存済みのWAVの変換にも対応します。FLACの圧縮レベル、MP3／AAC-LCの固定ビットレート・VBR品質、WMA Standardのビットレートを設定できます。
- **フォルダ名とファイル名**。アルバム名、アーティスト名、曲番号などをテンプレートに使えます。曲ごとのファイル名変更、保存前のファイル名・タグの確認、Windowsで使えない記号の全角置換、同名フォルダへの連番付けに対応します。
- **取り込み中と完了後の操作**。全体と曲ごとの進捗、処理中の曲、完了マークを表示します。保存後は保存先フォルダ、タグ編集、検証ログを開けます。完了音やCDの自動取り出しも設定できます。

### タグ編集と画面設定

- **MP3、FLAC、M4A（ALAC／AAC）、WAV、WMAのタグ編集**。一覧の並べ替え・絞り込み、項目のダブルクリックによる編集、複数ファイルの一括編集、曲番号の連番、拡張タグの追加、ジャケットの差し替え・削除に対応します。保存前に差分を確認し、元ファイルのバックアップを残せます。
- **取り込み後の曲情報の更新**。CD Info Worksでの取り込み時に保存したディスク情報を使い、曲情報を再検索してタグ編集に反映できます。 [タグ編集の使い方](docs/TAG-EDITOR.md)
- **テーマと曲一覧**。画面のテーマは「Classic Blue（標準）」と「ダーク」から選べます。メイン画面の曲一覧は横にスクロールでき、見出しの区切りをドラッグすると列幅を変えられ、ダブルクリックすると内容に合わせて調整できます。候補リストやジャケットとの境界もドラッグで動かせます。曲を選ぶと、一覧の下に取得元ごとの値を省略せずに表示します。

## 読み取り品質の検証

HL-DT-ST DVDRAM GP68Nを使い、読取オフセットを `+6` サンプルに設定した実CD1枚で、EAC 1.8とCD Info Worksが出力したWAVを比較しました。音声部分（PCM）のSHA-256は全5曲で一致しました。読み取れる範囲や再読み取りの結果は、ドライブの機能や盤の状態によって変わります。 [WAVを比較した条件と結果](docs/QUALITY-VALIDATION.md#同じ盤をeacとcd-info-worksで取り込んだwavの比較)

AccurateRipのデータベースへの接続には、運営元の第三者アクセス条件が適用されます。 [外部サービスの利用条件](docs/THIRD-PARTY-NOTICES.md#検索サービスとローカルデータ)

## データの扱い

曲情報を検索すると、Disc IDや曲長など、取得元に応じた情報を送信します。MusicBrainzへの通信では、開発元のお問い合わせURLをUser-Agentに含めます。Player 2.4のデータやMusic Center for PCのタグとジャケットは、利用者がPCに保存したファイルから読み取ります。曲情報を送信する機能は、利用者が送信を選んだときだけ、画面に表示した内容を送ります。 [接続先・送信内容・ローカル保存の詳細](docs/PRIVACY.md)

設定とCDごとの選択履歴は `%LOCALAPPDATA%\CDInfoWorks` に保存します。設定画面から設定を初期化でき、ユーザーデータフォルダに自動配置したFFmpegは確認のうえ削除できます。

## 不具合報告・要望

不具合・要望はGitHubで受け付けます。 [GitHub Issues](https://github.com/sake-mikan/cd-info-works/issues)

不具合の場合は、次の情報があると調査しやすくなります。

- CD Info WorksとWindowsのバージョン
- 取り込みで問題が起きたときは、光学ドライブの型番、読取オフセット、出力形式と設定
- 再現手順と、検証ログやスクリーンショットの該当箇所

共有する資料からは、メールアドレス、ユーザー名、個人フォルダのパス、音声やジャケット画像を除いてください。

## 翻訳と開発

表示言語は日本語、英語、中国語（簡体字・繁体字）、韓国語、スペイン語、フランス語、ドイツ語、イタリア語、ポルトガル語（ブラジル）、ロシア語、ポーランド語、オランダ語、トルコ語の14言語です。初めて起動したときはOSの表示言語に合わせ、用意のない言語なら英語で表示します。「設定」→「一般」→「言語」で変えられます。日本語と英語以外は機械的な下訳を含むため、おかしな表現があれば[Issue](https://github.com/sake-mikan/cd-info-works/issues)で教えてください。

翻訳を追加・修正するときは、ZIP展開先の `Language` にUTF-8のJSONを置き、アプリを起動し直して「設定」→「一般」の言語欄から選びます。既存のファイルを雛形にできます。 [翻訳ファイルの作り方](src/CDInfoWorks.Desktop/Language/README.md)

ソースからビルドする場合は .NET 10 SDKを使い、リポジトリのルートで実行します。

```powershell
dotnet restore CDInfoWorks.slnx --locked-mode
dotnet build CDInfoWorks.slnx -c Release --no-restore
dotnet test CDInfoWorks.slnx -c Release --no-build --no-restore
dotnet run --project src/CDInfoWorks.Desktop -c Release --no-build --no-restore
```

[設計資料](docs/ARCHITECTURE.md) · [変更履歴](CHANGELOG.md)

## ライセンス

CD Info Works本体にはMITライセンスを適用しています。外部ライブラリ、曲情報、画像には、それぞれのライセンスや利用条件が適用されます。製品名やサービス名に関する商標は各権利者に帰属します。 [MITライセンス](LICENSE) · [第三者ライセンスと外部サービスの利用条件](docs/THIRD-PARTY-NOTICES.md)

## 今後の計画

Mac版は[テスト版](#macテスト版)を公開し、[実機検証に協力してくれる方を募集しています](https://github.com/sake-mikan/cd-info-works/issues/1)。Linux版とMac版はテスト版の結果をもとに改善します。

## English summary

A **test build for Linux x64** is on the [v1.3.0 release page](https://github.com/sake-mikan/cd-info-works/releases/tag/v1.3.0). It has been tried only on Ubuntu 24.04 under WSL 2 with one USB drive. Playback, WMA Lossless and automatic updates are not available. See the [Linux notes](packaging/linux/README-Linux.md). A **test build for macOS 14 or later** (Apple silicon and Intel) is there too. It has never been tried with a real CD drive, and we are [looking for testers](https://github.com/sake-mikan/cd-info-works/issues/1). See the [Mac notes](packaging/macos/README-Mac.md).

CD Info Works is a standalone audio CD ripper, player, and tag editor for Windows 11 x64, maintained by the CD Info Master Project. It supports independent Test & Copy, PCM SHA-256 checksums, and side-by-side metadata comparison. Sources include MusicBrainz, Japanese freedb, locally saved Player 2.4 data, and the optional CD Info Master service. You can also import tags and embedded artwork from files ripped with Music Center for PC.

Download the installer (`-setup.exe`, no administrator rights needed) or the ZIP from [GitHub Releases](https://github.com/sake-mikan/cd-info-works/releases/latest). The interface is available in 14 languages, including English; change it under **Settings → General**.

From version 1.2.0 you can contribute the metadata you reviewed back, from the **Metadata** menu. Everything sent is shown first.

- **Add to MusicBrainz…** opens the MusicBrainz release editor in your browser with the titles filled in, or attaches this CD's disc ID to an existing release. Sign in to MusicBrainz, review, and submit there.
- **Submit to freedb Japanese…** shows the exact text to be sent. Choose a category and enter an email address. **Test submit** checks the text without changing anything; **Submit** overwrites the server's entry immediately. The connection is plain HTTP.
- **Submit to CD Info Master…** needs the album title and every track title. Accept the [submission terms](https://cdinfo-master.com/terms/submissions/) once, choose a new entry or a correction, then pass the check in your browser; the app sends the submission and shows a receipt number. The operators review submissions before they are published.

It also supports AccurateRip v1/v2 database verification and automatic drive offset lookup, with permission from the AccurateRip operator.

Rip to FLAC, ALAC, MP3 (LAME), AAC-LC, WAV, WMA Standard, or WMA Lossless, or create a CUE sheet with a single WAV or FLAC image. The tag editor supports MP3, FLAC, M4A, WAV, and WMA without re-encoding the audio.

Download the Windows x64 ZIP, extract all files, and open `CD Info Works.exe`. The ZIP includes the .NET runtime. From version 1.1.0, the app checks GitHub for new releases at startup (at most once a day; this can be turned off) and can download, verify, and install an update, then restart. The app starts in your system display language when it is one of the 14 included languages (English, Japanese, Simplified and Traditional Chinese, Korean, Spanish, French, German, Italian, Brazilian Portuguese, Russian, Polish, Dutch and Turkish) and in English otherwise. To change it, use **Settings → General → Language**, then save your settings. Corrections to the translations are welcome. [GitHub Releases](https://github.com/sake-mikan/cd-info-works/releases/latest) · [Report an issue](https://github.com/sake-mikan/cd-info-works/issues)

The detailed documentation is in Japanese. The translation guide is available in Japanese and English. [Architecture](docs/ARCHITECTURE.md) · [Tag editing](docs/TAG-EDITOR.md) · [Privacy](docs/PRIVACY.md) · [Translation guide](src/CDInfoWorks.Desktop/Language/README.md) · [MIT License](LICENSE)
