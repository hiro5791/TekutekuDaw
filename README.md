# Tekuteku DAW（てくてく作曲）

Windows の作曲アプリです。画面で音を置くことも、Claude にコマンドで置いてもらうこともでき、どちらの変更も同じ曲に入ります。表示は23言語に対応しています。

A music app for Windows. You place notes on screen, Claude places them with commands, and both go into the same song. The UI is in 23 languages.

マニュアル / Manual: [日本語](docs/manual/ja/README.md) | [English](docs/manual/en/README.md)（アプリで F1 / F1 in the app）

## ダウンロード / Download

[GitHub Releases](../../releases) から選びます。 / Choose a file from GitHub Releases.

| こんなとき / If you want to... | ファイル / File |
| --- | --- |
| 普通にインストールしたい（おすすめ） / Install normally (recommended) | `TekutekuDaw-<版>-x64-Setup.exe` |
| インストールせずに使いたい（USB メモリなど） / Use it without installing | `TekutekuDaw-<版>-x64-portable.zip` |

ARM の PC では `x64` の代わりに `arm64` を選んでください。動作環境は 64 ビットの Windows 10・11 です。 / Choose `arm64` on an ARM PC. Requires 64-bit Windows 10 or 11.

コード署名をしていないため、初めて開くときに「Windows によって PC が保護されました」（SmartScreen）と出ることがあります。**詳細情報** を押し、**実行** を押してください。リリースの `SHA256SUMS.txt` でファイルを確かめられます。 / The files are not code-signed, so SmartScreen may warn the first time: click **More info**, then **Run anyway**. You can check the files against `SHA256SUMS.txt`.

```powershell
Get-FileHash .\TekutekuDaw-<版>-x64-Setup.exe -Algorithm SHA256
```

| 版 / Version | 設定の保存先 / Settings | 曲 / Songs |
| --- | --- | --- |
| インストーラー版 / Installer | `%AppData%\Tekuteku DAW\settings.json` | `ドキュメント\Tekuteku DAW\` |
| ポータブル版 / Portable | `TekutekuDaw.exe` の隣の `Data\` | `ドキュメント\Tekuteku DAW\` |

テレメトリは送りません。インターネットにはつながりません（Claude からの操作は、この PC の中の localhost:8765 だけで受け付けます）。 / No telemetry. The app does not go online; it accepts Claude's commands only on localhost:8765.

ライセンス / License: MIT（[LICENSE](LICENSE)、[THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt)）

## ソースから動かす / Build from source

```powershell
dotnet build
```

```powershell
src\Daw.App\bin\Debug\net10.0-windows\TekutekuDaw.exe
```

最初の画面で、新しいプロジェクトを作るか、曲を開きます。曲のファイル（`*.tkdaw`、0.1.0 までの `*.tkd.json` も）を引数に渡すと、その曲をすぐ開きます。アプリがもう開いていれば、その窓で開きます。

## 使い方

マニュアル：[日本語](docs/manual/ja/README.md)　[English](docs/manual/en/README.md)

- 編曲画面でクリップ（音のまとまり）を並べ、ピアノロールで音を置く。ドラムは楽器名の付いたマス目で入力
- コードトラックにコード進行を書くと、伴奏やベースを自動で作れる
- 音色は内蔵シンセ12種（調整できる）、手持ちの WAV ファイル（サンプラー）、SoundFont（.sf2）から選べる
- ミキサーでトラックごとの音量・パン・エフェクト（イコライザー、コンプ、リバーブ、ディレイなど8種）を調整し、リバーブなどはバスで共有できる
- スペースキーで再生・停止、Ctrl+Z で元に戻す、Ctrl+Y でやり直す
- 青い音はあなたが置いた音、オレンジの音は Claude が置いた音

## コマンド（画面を使わない操作）

```powershell
src\Daw.Cli\bin\Debug\net10.0-windows\daw.exe help
```

例：

```powershell
daw add-track --name メロディ --instrument lead
daw chords "C G Am F" --at 1:1
daw chords-to-track --track 伴奏 --style arp
daw drums --track ドラム --kick "x...x...x...x..." --snare "....x.......x..."
daw add-notes --track メロディ --melody "E4/1 G4/1 A4/2" --at 1:1
daw sound --track メロディ --attack 0.05 --cutoff 2500
daw soundfont --track ピアノ --file GeneralUser.sf2 --preset 0
daw play
daw export wav 曲.wav
daw export mp3 曲.mp3
daw import-midi 曲.mid
```

`daw mcp` で、Claude 用の MCP サーバー（道具は `daw` と `screenshot`）として動きます。公式の MCP Registry（`io.github.hiro5791/tekuteku-daw`）と Glama に載っています。 / `daw mcp` runs an MCP server for Claude. It is listed in the official MCP Registry and on Glama.

[![Tekuteku DAW MCP server](https://glama.ai/mcp/servers/hiro5791/TekutekuDaw/badges/score.svg)](https://glama.ai/mcp/servers/hiro5791/TekutekuDaw)

1曲は1つのフォルダ（プロジェクト）にまとまります。ふだんは「ドキュメント\Tekuteku DAW\曲名」で、中に曲のデータ `曲名.tkdaw`（人が読める JSON。0.1.0 までは `曲名.tkd.json`）、取り消し用の履歴 `曲名.tkdaw.history`、録音した音の「録音」、書き出したファイルの「書き出し」が入ります。

## 配布物を作る / Make the release files

```powershell
./build/publish.ps1 -Distro Portable -Arch x64    # Portable / Installer、x64 / arm64
```

出力は `artifacts\` に置かれます。リリースは `v<版>` のタグを main に push すると、GitHub Actions（`.github/workflows/release.yml`）がポータブル版とインストーラー版を作り、GitHub Releases に下書きを作ります。 / Pushing a `v<version>` tag makes GitHub Actions build both versions and create a draft release.

## テスト

```powershell
python tests\smoke.py
```
