# Tekuteku DAW（てくてく作曲）

Windows の作曲アプリ。条件は2つ：高機能な作曲アプリであること、Claude が画面を触らずに全機能を操作でき、利用者と一緒に曲を作れること。公開する予定（名前は仮）。

## 構成

- `src/Daw.Core` … 曲データ、履歴、内蔵シンセ、WAV・MIDI・画像の書き出し、文言の辞書。画面とコマンドの両方が使う
- `src/Daw.App` … 画面つきのアプリ（WPF、`TekutekuDaw.exe`）。Claude のコマンドを受ける窓口（`http://localhost:8765`）を持つ
- `src/Daw.Cli` … 画面なしのコマンド（`daw.exe`）。Claude はこれを呼ぶ

```powershell
dotnet build
```

アプリが動いているあいだはビルドできない（DLL を使っているため）。先にアプリを閉じる。

## Claude からの操作

`src/Daw.Cli/bin/Debug/net10.0-windows/daw.exe help` に一覧がある。日本語で出すには環境変数 `TEKUTEKU_LANG=ja`。

- プロジェクトは1曲1フォルダ：`ドキュメント\Tekuteku DAW\曲名\`（`曲名.tkdaw`・履歴・「録音」・「書き出し」）。曲のファイルの拡張子は 0.1.1 から `.tkdaw`（ダブルクリックで開けるように。中身は JSON。インストーラー版は FileAssociation.cs が HKCU に、Store 版は AppxManifest.xml で関連付ける。ポータブル版は関連付けない）。0.1.0 までの `.tkd.json` もずっと開けて、名前を変えずに保存する（2026-12-14 ゆか「互換性も維持してください」）。`daw new 曲名 [--dir]` で作る（`.tkdaw` か `.tkd.json` で終わるパスを渡すと前からのファイルだけの曲）。`daw open <フォルダ>`（アプリで開く）、`daw save-as 新しい名前`（フォルダごと写して開く）、`daw projects`（最近の一覧）。前の版の曲（ファイル＋隣の「曲名.files」）もそのまま開ける。
- アプリの画面：メニュー（ファイル・編集・トラック・録音・表示・設定・ヘルプ）、1行目は再生・録音・位置・テンポ・拍子・キー・メトロノーム・鍵盤・元に戻すと画面の切り替え、2行目はいまの画面の道具だけ。引数なしで起動すると最初の画面（新しいプロジェクト・開く・最近）。
- 設定は %APPDATA%\Tekuteku DAW\settings.json。テストでは `TEKUTEKU_SETTINGS` で別のファイルにする（ゆかの「最近のプロジェクト」を汚さない）。`TEKUTEKU_PORT` で受け口の番号を変えられる（ゆかのアプリが 8765 を使っているときに試すため。daw と同じ値にする）。`TEKUTEKU_DOCUMENTS` を付けると、プロジェクトを置く最初の場所（ドキュメント\Tekuteku DAW）のドキュメントの部分をその場所にする。記事やマニュアルの画面を撮るときは `TEKUTEKU_DOCUMENTS=C:\Users\user\Documents` で起動し、ゆかのユーザー名を写さない（2026-12-14）。窓だけを撮るときは PrintWindow を使う（`daw screenshot` は曲を開いているときだけ）。
- アプリが同じプロジェクトを開いていれば、コマンドはアプリに届き、画面にすぐ出る。開いていなければプロジェクトファイル（`*.tkdaw`／`*.tkd.json`）を直接書き換える。
- **アプリのウィンドウをクリックやキー入力で操作しない。** 画面を見たいときは `daw screenshot <png>`、曲の中身は `daw state`、音は `daw export wav` で書き出して確かめる。
- 位置は拍の数（4分音符＝1、先頭＝0）か "小節:拍"（"5:1"＝5小節目の1拍目、どちらも1から数える）。長さは拍。中央のドは C4（60）。
- 音はトラックの「クリップ」に入る。クリップの中の音の位置はクリップの頭から数える（`daw state` は曲の頭からの位置で表示する）。クリップは id（`c12`）か名前で指定できる。
- コード進行はコードトラック（`daw chords`）に置き、伴奏は `daw chords-to-track` で作れる。ドラムは `daw drums`。
- 音色は `daw sounds` で一覧。内蔵シンセは `daw sound --track T --cutoff 1200 …`（プリセットとの差だけをトラックの `sound` に保存）、手持ちの音は `daw sample`（プロジェクトの「録音」に写す）、SoundFont は `daw soundfont`（写さず場所を覚える。置き場所は ドキュメント\Tekuteku DAW\SoundFonts）、中身は `daw soundfont-list`。
- ミキサーは `daw mixer` で一覧。エフェクトは `daw effects` で種類と項目、`daw add-effect` / `set-effect <id>` / `remove-effect`、センドは `daw send --track T --bus B --level 0.3`。新しい曲にはリバーブとディレイのバスが最初からある。音の流れ：トラック → エフェクト → 音量・パン → マスター（センドはフェーダーのあとからバスへ）→ マスターのエフェクト → 音量。
- オートメーションは `daw automation --track T --param volume|pan|send:バス名|f12.cutoff --points "1:1=0.8, 9:1=0.2"`（`--bus` `--master` も可、`--clear` で消す）、一覧は `daw automation-list`。点のあいだは直線、エフェクトの値は 256 フレームごとに読み直す。
- 録音：オーディオトラック（`add-track --audio`）はマイク、楽器のトラックは鍵盤（MIDI キーボード・PC のキーボード）。`daw record --track T --from 5:1 --bars 4`（アプリが要る）、`daw import-audio`、`trim-clip`、`set-clip --gain --fade-in --fade-out`、`devices`、`rec-settings`、`metronome on|off`。録った音はプロジェクトの「録音」フォルダに置く。音声のクリップはテンポで伸び縮みしない。
- 入出力：`daw import-midi <file> [--at] [--tempo true|false]`（トラック・チャンネルごとに1本、GM の音色を近い内蔵の音色に、空の曲ならテンポ・拍子・マーカーも。文字は UTF-8 か Shift-JIS）、`daw export mp3 <file> [--bitrate 192]`（Windows の Media Foundation）、`daw export stems <フォルダ> [--mp3]`（ミュート以外のトラックを1本ずつ、同じ長さで）。
- MCP サーバー：`daw mcp`（標準入出力の JSON-RPC）。道具は `daw`（args をそのまま daw.exe に渡す）と `screenshot`（view・track を指定可）。Claude Code には 2026-12-13 にゆかの了承で登録済み（`-s user`、Debug の daw.exe を指す。MCP が動いているとビルドで daw.exe が使用中になることがある）。
- **SoundFont などのファイルをダウンロードするときは、ゆかに了承を取る**（配布元と利用条件も伝える）。
- 変更を確かめるときは `daw state --brief`（音を省く）、`daw export arrange <png>`（編曲画面の画像）、`daw export png <png> --track T`（ピアノロールの画像）。
- 動作の確認は `python tests/smoke.py`（コマンド・MIDI・WAV の音の高さとテンポ、音色・サンプラー・SoundFont・ミキサー・録音・プロジェクトのフォルダ・MIDI の読み込み・MP3・トラックごと・MCP。SoundFont は `tests/make_test_sf2.py` で小さなものを作って使う）。

## 守ること

- **機能を足すときは、画面と同時にコマンドも足す。** 画面でしかできない操作を作らない。
- **曲の変更はすべて `Session.Apply`（操作を表す JSON）を通す。** 画面の編集もここを通る。履歴と取り消しがここで付く。
- **画面に出る文言は直接書かず、`Loc.T("キー")` で引く。** 文言は `src/Daw.Core/Strings/<言語>.json` に23言語ぶん置く（TekuTeku Hex Editor と同じ：ar cs de el en es fa fr hu id it ja ko pl pt ro ru th tr uk vi zh-Hans zh-Hant）。キーを足したら23個すべてに足す。無いキーは英語、次に日本語で表示される。
- 再生と書き出しは同じ `Synth.Render` を使う（聞いた音と書き出した音を変えない）。
- 利用者への返答は日本語で簡潔に。
- 画面の操作を変えたら、`docs/manual/ja` と `docs/manual/en` のマニュアルも直す。
- アイコンは `python assets/icon/make_icon.py` で作り直せる（`src/Daw.App/app.ico` を書き出す）。

## 作る順番

1. 最小版（済）：ピアノロール、内蔵シンセ、再生、保存、コマンド、取り消し、WAV・MIDI・画像の書き出し、23言語
2. 編曲画面（クリップ、マーカー、テンポ・拍子の途中変更）、ピアノロールの強化（強さ、クオンタイズ、スケール表示、コードトラック）、ドラムのマス目入力（済）
3. 音源（シンセの強化、サンプラー、SoundFont）（済）
4. ミキサー（バス、センド、EQ、コンプレッサー、リバーブ、ディレイ、オートメーション）（済）
5. 録音（オーディオトラック、テイク、遅れの補正、メトロノーム）（済）
6. 入出力（MIDI の読み込み、MP3、トラックごとの書き出し、MIDI キーボード）、Claude 用の MCP サーバー（済）

## 公開（2026-12-13 準備。HexEditor にならう）

- 版は Git のタグ `v<版>` だけで決める（`Directory.Build.props` の `DawVersion`）。変更は `CHANGELOG.md` の `## [<版>]` に書く（無いとリリースが止まる）。
- 配布物は `build/publish.ps1 -Distro Portable|Installer -Arch x64|arm64 [-Version]`。ポータブル版は exe の隣の `portable.marker` で設定を `Data\` に置く。インストーラー版だけ Velopack を入れる（`-p:DawDistro=Installer`、`DAW_VELOPACK`）。マニュアルは `build/manual.py` で HTML にして `manual\<言語>\index.html` に置く。
- `.github/workflows/release.yml` がタグの push でビルド・確認・GitHub Releases の下書きまで行う。公開ボタンはゆかが押す（了承があれば Claude が `gh release edit --draft=false`）。リポジトリは https://github.com/hiro5791/TekutekuDaw （公開、2026-12-13 ゆかの了承で作成）。v0.1.0 を 2026-12-13 に公開した。
- `.ps1` は BOM 付きの UTF-8 にする（Windows PowerShell 5.1 が日本語のコメントで引数を読み違える）。
- Microsoft Store：Store ID `9MTWLL1QJK17`（https://apps.microsoft.com/detail/9MTWLL1QJK17 ）。身元は `build/store/identity.json`。提出物は `build/publish.ps1 -Distro Msix` → `build/store/bundle-msix.ps1` の `.msixbundle`（150 MB 近くあり、Chrome の拡張からは上げられないのでゆかがドラッグする）。2026-12-13 に v0.1.0（0.1.999.0）を提出（認定中・合格したらすぐ公開）。掲載情報は 23 言語（日英は `build/store/listing/`、ほかは翻訳を Partner Center に直接入力）、スクリーンショットは `build/store/screenshots/`（日本語以外は英語版）。審査担当者への注意書きは「追加のテスト情報」に英語で入れてある。プライバシーポリシーとマニュアルは GitHub Pages（https://hiro5791.github.io/TekutekuDaw/ 、`.github/workflows/pages.yml`）。
- winget：パッケージ ID `hiro5791.TekutekuDaw`（インストーラー版の Setup.exe、x64 と arm64）。ひな形は `build/winget/`、`build/winget-manifests.ps1 -Version <版> -Sha256Sums SHA256SUMS.txt -OutDir <出力先>` で埋めて `winget validate --manifest <出力先>` で確かめる。最初の版は microsoft/winget-pkgs に手で PR を出す（ゆかの了承を取ってから）。v0.1.0 は 2026-12-13 に https://github.com/microsoft/winget-pkgs/pull/505277 で提出（フォーク hiro5791/winget-pkgs の枝 hiro5791.TekutekuDaw-0.1.0）。2 回目からは `.github/workflows/winget.yml` がリリースの公開で `wingetcreate update --submit` する。それには Secrets の `WINGET_TOKEN`（public_repo 権限の GitHub トークン）が要る。2026-12-13 時点で未設定。
- MCP の一覧：公式の MCP Registry には MCP バンドル（`.mcpb`）で載せる。`python build/mcpb/pack.py --version <版>` が daw を 1 ファイルの実行ファイル（自己完結・x64、約 75 MB）にして `tekuteku-daw-mcp-<版>.mcpb` を作る（ファイル名に "mcp" が要る）。それをその版の GitHub Releases に載せ、`build/mcpb/server.json` の {{VERSION}} と {{SHA256}} を埋めて `mcp-publisher publish` する（名前は `io.github.hiro5791/tekuteku-daw`、GitHub でのログインはゆかが行う）。manifest.json は mcpb の schema v0.3、server.json は 2025-12-11 の schema で確かめてある。リリースのワークフローにはまだ入れていない。v0.1.0 は 2026-12-13 に登録した（バンドルは v0.1.0 のリリースに後から追加し、SHA256SUMS.txt にも行を足した。登録後に mcp-publisher logout 済み）。ほかの一覧：PulseMCP は受付停止中で、再開したら公式の Registry から自動で取り込むとのこと。mcp.so は有料（$69）の即時掲載の案内しか見えないので出していない。awesome-mcp-servers（punkpeye）は Glama の掲載ページへのリンクが PR の条件。Glama は 2026-12-13 に hiro5791 の GitHub でアカウントを作り（hiro5791@gmail.com）、「Runs from source」で申請した（審査待ち。通ると Dockerfile を出す案内がメールで来て、その自動チェックに通ると検索に出る。Windows 専用なので通らないかもしれない）。Glama は同日に承認され、https://glama.ai/mcp/servers/hiro5791/TekutekuDaw に載った（検索に出るには Claim と Dockerfile の自動チェックが要る。まだしていない）。README に Glama のバッジを置き、awesome-mcp-servers に PR を出した：https://github.com/punkpeye/awesome-mcp-servers/pull/22865（フォーク hiro5791/awesome-mcp-servers の枝 add-tekuteku-daw、Art & Culture に1行）。AlternativeTo にも 2026-12-13 に申請した（無料の通常の順番待ち。有料の優先審査は使っていない）。KVR Audio は登録ページが AI によるアカウント作成を禁じているので、ゆかが自分で登録する。Vector：既存の作者アカウント（ログインはゆか）で 2026-12-13 に登録した（SE530328、ファイル PS793840「てくてく作曲 0.1.0」公開依頼中）。掲載先は Windows 用 > 画像＆サウンド > 音楽関係 > ミュージックエディタ、取り扱いはフリーソフト(寄付歓迎)、X64・Win10/11。ファイルは「ダウンロード指示」で GitHub Releases のポータブル版 x64 の URL を渡した（公開ファイル名 TekutekuDaw-0.1.0-portable.zip）。新しい版はソフト詳細の「追加登録」で同じように足す。ブログの「自作アプリとツール」の一覧（tekuteku.online、日本語 5436／英語 5693）への追加は、Microsoft Store に載ってから行う（2026-12-13 ゆか）。Store は 2026-12-14 に公開され（9MTWLL1QJK17）、同じ日に両方の「Windowsアプリ」（英語は Windows Apps）の末尾に足した。
