# 外部依存ライセンス台帳

復元済み project.assets.json と各パッケージの .nuspec を根拠に生成。直接・推移的依存と開発用依存を含みます。
ライセンス式は各パッケージの申告値です。Windows x64版に含めるライセンス原文とネイティブライブラリの通知は、下の「配布ZIPで使う外部ソフトウェア」に記載しています。
更新: `powershell -File scripts/Update-LicenseInventory.ps1`（先にソリューションを復元）。

| Package / version | License declaration | Package source |
| --- | --- | --- |
| Avalonia.Angle.Windows.Natives/2.1.27548.20260419 | [同梱ライセンス](licenses/Avalonia.Angle.Windows.Natives-2.1.27548.20260419/LICENSE.txt) | [NuGet](https://www.nuget.org/packages/Avalonia.Angle.Windows.Natives/2.1.27548.20260419) |
| Avalonia.BuildServices/11.3.2 | MIT | [NuGet](https://www.nuget.org/packages/Avalonia.BuildServices/11.3.2) |
| Avalonia.Desktop/12.1.6 | MIT | [NuGet](https://www.nuget.org/packages/Avalonia.Desktop/12.1.6) |
| Avalonia.FreeDesktop.AtSpi/12.1.6 | MIT | [NuGet](https://www.nuget.org/packages/Avalonia.FreeDesktop.AtSpi/12.1.6) |
| Avalonia.FreeDesktop/12.1.6 | MIT | [NuGet](https://www.nuget.org/packages/Avalonia.FreeDesktop/12.1.6) |
| Avalonia.HarfBuzz/12.1.6 | MIT | [NuGet](https://www.nuget.org/packages/Avalonia.HarfBuzz/12.1.6) |
| Avalonia.Native/12.1.6 | MIT | [NuGet](https://www.nuget.org/packages/Avalonia.Native/12.1.6) |
| Avalonia.Remote.Protocol/12.1.6 | MIT | [NuGet](https://www.nuget.org/packages/Avalonia.Remote.Protocol/12.1.6) |
| Avalonia.Skia/12.1.6 | MIT | [NuGet](https://www.nuget.org/packages/Avalonia.Skia/12.1.6) |
| Avalonia.Themes.Fluent/12.1.6 | MIT | [NuGet](https://www.nuget.org/packages/Avalonia.Themes.Fluent/12.1.6) |
| Avalonia.Win32/12.1.6 | MIT | [NuGet](https://www.nuget.org/packages/Avalonia.Win32/12.1.6) |
| Avalonia.X11/12.1.6 | MIT | [NuGet](https://www.nuget.org/packages/Avalonia.X11/12.1.6) |
| Avalonia/12.1.6 | MIT | [NuGet](https://www.nuget.org/packages/Avalonia/12.1.6) |
| CommunityToolkit.Mvvm/8.4.2 | MIT | [NuGet](https://www.nuget.org/packages/CommunityToolkit.Mvvm/8.4.2) |
| HarfBuzzSharp.NativeAssets.Linux/8.3.1.3 | MIT | [NuGet](https://www.nuget.org/packages/HarfBuzzSharp.NativeAssets.Linux/8.3.1.3) |
| HarfBuzzSharp.NativeAssets.macOS/8.3.1.3 | MIT | [NuGet](https://www.nuget.org/packages/HarfBuzzSharp.NativeAssets.macOS/8.3.1.3) |
| HarfBuzzSharp.NativeAssets.WebAssembly/8.3.1.3 | MIT | [NuGet](https://www.nuget.org/packages/HarfBuzzSharp.NativeAssets.WebAssembly/8.3.1.3) |
| HarfBuzzSharp.NativeAssets.Win32/8.3.1.3 | MIT | [NuGet](https://www.nuget.org/packages/HarfBuzzSharp.NativeAssets.Win32/8.3.1.3) |
| HarfBuzzSharp/8.3.1.3 | MIT | [NuGet](https://www.nuget.org/packages/HarfBuzzSharp/8.3.1.3) |
| MicroCom.Runtime/0.11.6 | MIT | [NuGet](https://www.nuget.org/packages/MicroCom.Runtime/0.11.6) |
| NAudio.Core/3.3.0 | [MIT](licenses/NAudio-3.3.0/LICENSE.txt) | [NuGet](https://www.nuget.org/packages/NAudio.Core/3.3.0) |
| NAudio.Midi/3.3.0 | [MIT](licenses/NAudio-3.3.0/LICENSE.txt) | [NuGet](https://www.nuget.org/packages/NAudio.Midi/3.3.0) |
| NAudio.WinMM/3.3.0 | [MIT](licenses/NAudio-3.3.0/LICENSE.txt) | [NuGet](https://www.nuget.org/packages/NAudio.WinMM/3.3.0) |
| Microsoft.CodeCoverage/17.14.1 | MIT | [NuGet](https://www.nuget.org/packages/Microsoft.CodeCoverage/17.14.1) |
| Microsoft.NET.Test.Sdk/17.14.1 | MIT | [NuGet](https://www.nuget.org/packages/Microsoft.NET.Test.Sdk/17.14.1) |
| Microsoft.TestPlatform.ObjectModel/17.14.1 | MIT | [NuGet](https://www.nuget.org/packages/Microsoft.TestPlatform.ObjectModel/17.14.1) |
| Microsoft.TestPlatform.TestHost/17.14.1 | MIT | [NuGet](https://www.nuget.org/packages/Microsoft.TestPlatform.TestHost/17.14.1) |
| Newtonsoft.Json/13.0.3 | MIT | [NuGet](https://www.nuget.org/packages/Newtonsoft.Json/13.0.3) |
| SkiaSharp.NativeAssets.Linux/3.119.4 | MIT | [NuGet](https://www.nuget.org/packages/SkiaSharp.NativeAssets.Linux/3.119.4) |
| SkiaSharp.NativeAssets.macOS/3.119.4 | MIT | [NuGet](https://www.nuget.org/packages/SkiaSharp.NativeAssets.macOS/3.119.4) |
| SkiaSharp.NativeAssets.WebAssembly/3.119.4 | MIT | [NuGet](https://www.nuget.org/packages/SkiaSharp.NativeAssets.WebAssembly/3.119.4) |
| SkiaSharp.NativeAssets.Win32/3.119.4 | MIT | [NuGet](https://www.nuget.org/packages/SkiaSharp.NativeAssets.Win32/3.119.4) |
| SkiaSharp/3.119.4 | MIT | [NuGet](https://www.nuget.org/packages/SkiaSharp/3.119.4) |
| TagLibSharp/2.3.0 | [LGPL-2.1-only](licenses/TagLibSharp-2.3.0/LICENSE.txt) | [NuGet](https://www.nuget.org/packages/TagLibSharp/2.3.0) · [対応するソース](https://github.com/mono/taglib-sharp/tree/TaglibSharp-2.3.0.0) |
| Tmds.DBus.Protocol/0.94.1 | MIT | [NuGet](https://www.nuget.org/packages/Tmds.DBus.Protocol/0.94.1) |
| xunit.abstractions/2.0.3 | [旧形式のライセンス参照](https://raw.githubusercontent.com/xunit/xunit/master/license.txt)（式なし・配布前に確認） | [NuGet](https://www.nuget.org/packages/xunit.abstractions/2.0.3) |
| xunit.analyzers/1.18.0 | Apache-2.0 | [NuGet](https://www.nuget.org/packages/xunit.analyzers/1.18.0) |
| xunit.assert/2.9.3 | Apache-2.0 | [NuGet](https://www.nuget.org/packages/xunit.assert/2.9.3) |
| xunit.core/2.9.3 | Apache-2.0 | [NuGet](https://www.nuget.org/packages/xunit.core/2.9.3) |
| xunit.extensibility.core/2.9.3 | Apache-2.0 | [NuGet](https://www.nuget.org/packages/xunit.extensibility.core/2.9.3) |
| xunit.extensibility.execution/2.9.3 | Apache-2.0 | [NuGet](https://www.nuget.org/packages/xunit.extensibility.execution/2.9.3) |
| xunit.runner.visualstudio/3.1.4 | Apache-2.0 | [NuGet](https://www.nuget.org/packages/xunit.runner.visualstudio/3.1.4) |
| xunit/2.9.3 | Apache-2.0 | [NuGet](https://www.nuget.org/packages/xunit/2.9.3) |

## 配布ZIPで使う外部ソフトウェア

- Avaloniaのアプリ起動部分にはAvaloniaのMITテンプレートに由来する構成を使っています。配布アイコンはCD Info Works用のデザインです。 [Avaloniaテンプレートのライセンス](licenses/Avalonia.Templates/LICENSE.txt)
- Avalonia 12.1.6とANGLEのライセンス原文を同梱します。 [Avalonia](licenses/Avalonia-12.1.6/LICENSE.txt) · [ANGLE](licenses/Avalonia.Angle.Windows.Natives-2.1.27548.20260419/LICENSE.txt)
- 描画と文字の処理にSkiaSharpとHarfBuzzSharpを使います。配布ZIPにはWin32ネイティブ版の第三者通知も含めます。 [SkiaSharpのライセンス](licenses/SkiaSharp-3.119.4/LICENSE.txt) · [SkiaSharpの第三者通知](licenses/SkiaSharp-3.119.4/THIRD-PARTY-NOTICES.txt) · [HarfBuzzSharpのライセンス](licenses/HarfBuzzSharp-8.3.1.3/LICENSE.txt) · [HarfBuzzSharpの第三者通知](licenses/HarfBuzzSharp-8.3.1.3/THIRD-PARTY-NOTICES.txt)
- 実行時に使うCommunityToolkit.Mvvm、MicroCom.Runtime、Tmds.DBus.Protocol、System.Numerics.Tensorsのライセンスと、該当パッケージの第三者通知を同梱します。 [CommunityToolkit.Mvvm](licenses/CommunityToolkit.Mvvm-8.4.2/LICENSE.md) · [MicroCom.Runtime](licenses/MicroCom.Runtime-0.11.6/LICENSE.txt) · [Tmds.DBus.Protocol](licenses/Tmds.DBus.Protocol-0.94.1/LICENSE.txt) · [System.Numerics.Tensors](licenses/System.Numerics.Tensors-9.0.0/LICENSE.txt)
- CDの再生出力にはNAudio.WinMMを使います。 [NAudioのソース](https://github.com/naudio/NAudio/tree/v3.3.0) · [同梱ライセンス](licenses/NAudio-3.3.0/LICENSE.txt)

- FLAC / ALAC / MP3 / AACなどはFFmpegを外部プロセスとして使います。配布ZIPにはFFmpegを入れていません。Windows x64でFFmpegが見つからない場合は、GyanのFFmpeg 9.0.2 Essentials Build（GPLv3）を配布元から取得します。SHA-256を確認し、取得したビルドのライセンスをエンコーダと同じ場所に保存します。 [FFmpegのライセンス](https://ffmpeg.org/legal.html) [Gyanの配布ページ](https://www.gyan.dev/ffmpeg/builds/) [固定版のSHA-256](https://www.gyan.dev/ffmpeg/builds/packages/ffmpeg-9.0.2-essentials_build.zip.sha256) [対応するFFmpegのソース](https://github.com/FFmpeg/FFmpeg/tree/946fcce07b)
- 利用者が用意したLAME（LGPL）の `lame.exe` または互換の `lame_enc.dll` を設定できます。配布ZIPに含まれるLAME用実行ファイルは、利用者が指定したDLLを別プロセスで呼び出すCD Info Worksの補助プログラムです。 [LAMEのライセンス案内](https://lame.sourceforge.io/)
- 保存済み音声のタグ編集には、TagLibSharp 2.3.0（LGPL-2.1-only、Copyright © Brian Nickel and contributors）を使います。交換可能な `TagLibSharp.dll` を別ファイルとして配置し、対応ソースとビルド手順を配布ZIP内の `docs/licenses/TagLibSharp-2.3.0/TagLibSharp-2.3.0-source.zip` に収録します。 [ライセンス原文](licenses/TagLibSharp-2.3.0/LICENSE.txt) · [上流のソース](https://github.com/mono/taglib-sharp/tree/TaglibSharp-2.3.0.0)
- .NETのライセンスと第三者通知は、配布ZIPの `runtime/LICENSE.txt` と `runtime/ThirdPartyNotices.txt` に収録します。Linuxテスト版とMacテスト版では `docs/licenses/dotnet-runtime-<バージョン>` に収録します。
- CD Info Works本体のコードには[MITライセンス](../LICENSE)を適用します。ライブラリ、外部ソフトウェア、検索結果や画像にはそれぞれの条件があります。

## 検索サービスとローカルデータ

- MusicBrainzのAPIは非商用利用と商用利用で条件が異なります。データも、コアデータはCC0、ジャンルの関連づけなどの補足データはCC BY-NC-SA 3.0です。アプリは連絡先付きのUser-Agentとリクエスト間隔を使います。[API](https://musicbrainz.org/doc/MusicBrainz_API) · [データライセンス](https://musicbrainz.org/doc/MusicBrainz_Database) · [アクセス間隔](https://musicbrainz.org/doc/MusicBrainz_API/Rate_Limiting)
- Cover Art Archiveの画像は各権利者が著作権を持ちます。画像の公開や再配布には、その画像に適用される条件を確認してください。[Cover Art Archive](https://coverartarchive.org/)
- freedb日本語とCD Info Masterには曲情報の読み取りで接続します。 [freedb日本語](http://freedbtest.dyndns.org/test.html) · [CD Info Master](https://cdinfo-master.com/)
- AccurateRipのデータベース照合と補正値の自動取得に使います。データベースへの第三者アプリからの接続には、運営元Illustrateとの事前合意が必要です。CD Info Worksは2026年12月4日に、照合と補正値一覧の取得について運営元から許可を得ています。商用利用には別途ライセンスが必要です。 [AccurateRipの第三者アクセス条件](https://www.accuraterip.com/3rdparty-access.htm)
- PlayerとMusic Center for PCは、手元のファイルを読み取る場合に限って利用します。元アプリ、そのデータベース、取得済みメタデータ、画像は同梱しません。Gracenoteに直接接続する機能はありません。ローカルファイルに入っているタグや画像にも元の提供条件が適用される場合があります。利用する版の条件を確認してください。[VUPlayerの旧製品案内](https://www.vuplayer.com/legacy.html#player) · [Sonyの製品案内](https://support.sony.jp/electronics/support/articles/MC4PC020001) · [Sonyの旧版使用許諾](https://support.sony.jp/electronics/support/articles/MC4PC010003)
- アプリが接続する先と送信内容は[通信とローカル保存](PRIVACY.md)に記載しています。
