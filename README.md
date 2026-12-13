# Tekuteku DAW（てくてく作曲）

Windows の作曲アプリです。画面で音を置くことも、Claude にコマンドで置いてもらうこともでき、どちらの変更も同じ曲に入ります。表示は23言語に対応しています。

## 起動

```powershell
dotnet build
```

```powershell
src\Daw.App\bin\Debug\net10.0-windows\TekutekuDaw.exe
```

最初の画面で、新しいプロジェクトを作るか、曲を開きます。曲のファイル（`*.tkd.json`）を引数に渡すと、その曲をすぐ開きます。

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

`daw mcp` で、Claude 用の MCP サーバー（道具は `daw` と `screenshot`）として動きます。

1曲は1つのフォルダ（プロジェクト）にまとまります。ふだんは「ドキュメント\Tekuteku DAW\曲名」で、中に曲のデータ `曲名.tkd.json`（人が読める JSON）、取り消し用の履歴 `曲名.tkd.json.history`、録音した音の「録音」、書き出したファイルの「書き出し」が入ります。

## テスト

```powershell
python tests\smoke.py
```
