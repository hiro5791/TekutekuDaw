# Tekuteku DAW（てくてく作曲）

Windows の作曲アプリです。画面で音を置くことも、Claude にコマンドで置いてもらうこともでき、どちらの変更も同じ曲に入ります。表示は23言語に対応しています。

## 起動

```powershell
dotnet build
```

```powershell
src\Daw.App\bin\Debug\net10.0-windows\TekutekuDaw.exe songs\最初の曲.tkd.json
```

プロジェクトを指定しないと「ドキュメント\Tekuteku DAW」に最初の曲を作って開きます。

## 画面の操作

- クリックで音を置く。ドラッグで移動。音の右端をドラッグで長さを変える。右クリックで削除
- スペースキーで再生・停止、Ctrl+Z で元に戻す、Ctrl+Y でやり直す
- 青い音はあなたが置いた音、オレンジの音は Claude が置いた音

## コマンド（画面を使わない操作）

```powershell
src\Daw.Cli\bin\Debug\net10.0-windows\daw.exe help
```

例：

```powershell
daw add-track --name メロディ --instrument lead
daw add-notes --track メロディ --melody "C4/1 D4/1 E4/1 G4/1"
daw add-chord --track コード --chord Am7 --at 4
daw play
daw export wav 曲.wav
```

曲のデータは `*.tkd.json`（人が読める JSON）、取り消し用の履歴は隣の `*.tkd.json.history` に保存されます。
