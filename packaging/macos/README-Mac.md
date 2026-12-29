# CD Info Works for Mac (test build)

**日本語**

動作テスト用のMac版です。**実際のCDドライブではまだ一度も試していません。** うまくいった場合も、いかなかった場合も、[Issue](https://github.com/sake-mikan/cd-info-works/issues/1)で教えてください。

1. Macに合うファイルを開きます。Apple シリコンは `macos-arm64`、Intel は `macos-x64` です。macOS 14以降が必要です。
2. `CD Info Works` を `Applications` にドラッグします。
3. 開くと、開発元を確認できないという警告が出ます。「完了」で閉じ、「システム設定」→「プライバシーとセキュリティ」の下のほうにある「このまま開く」を押します。Appleの署名と公証を受けていないためです。気になる方は使わないでください。
4. 音楽CDを入れ、Finderに表示されてから、アプリでCDを読み取ります。「ミュージック」が開いたら終了してください。リムーバブルボリュームへのアクセスを求められたら許可します。

- WAVはそのまま保存できます。FLACやMP3などにはFFmpegが必要です。[Homebrew](https://brew.sh/ja/)の `brew install ffmpeg` で入れると、自動で見つけます。
- 曲の再生、WMA Lossless、PlayerとMusic Center for PCとの連携、ディスクの端より外側の読み取り、自動更新は使えません。
- 設定は `~/Library/Application Support/CDInfoWorks` に保存します。

**English**

This is a test build. **It has never been tried with a real CD drive.** Please report what happens, good or bad, in [this issue](https://github.com/sake-mikan/cd-info-works/issues/1).

1. Open the file for your Mac: `macos-arm64` for Apple silicon, `macos-x64` for Intel. It needs macOS 14 or later.
2. Drag `CD Info Works` to `Applications`.
3. macOS warns that it cannot verify the developer. Choose **Done**, then **System Settings → Privacy & Security → Open Anyway**. The app is not signed with an Apple developer certificate or notarized. If that worries you, please do not use it.
4. Insert an audio CD, wait until it appears in the Finder, then read it in the app. Quit Music if it opens. Allow access to removable volumes if asked.

- WAV works as it is. FLAC, MP3 and the other formats need FFmpeg: after `brew install ffmpeg` with [Homebrew](https://brew.sh), the app finds it.
- Track playback, WMA Lossless, Player and Music Center for PC data, reading past the disc edges, and automatic updates are not available.
- Settings are kept in `~/Library/Application Support/CDInfoWorks`.
