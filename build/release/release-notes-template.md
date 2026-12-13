## Which file should I download?

| If you want to... | Download |
| --- | --- |
| Install Tekuteku DAW normally (recommended) | `TekutekuDaw-{{VERSION}}-x64-Setup.exe` |
| Use it without installing (USB drive, no admin rights) | `TekutekuDaw-{{VERSION}}-x64-portable.zip` |

Choose `arm64` instead of `x64` on an ARM PC (for example Snapdragon). To check which one you have: Settings > System > About > "System type". 32-bit Windows is not supported.

## Changes

{{CHANGELOG}}

## Windows SmartScreen

The installer and the portable version are not code-signed, so Windows may show "Windows protected your PC" the first time you run them. Click **More info** and then **Run anyway**. You can check a download against `SHA256SUMS.txt` first:

```powershell
Get-FileHash .\TekutekuDaw-{{VERSION}}-x64-Setup.exe -Algorithm SHA256
```

---

## どのファイルを選べばいいか

| こんなとき | ファイル |
| --- | --- |
| 普通にインストールしたい（おすすめ） | `TekutekuDaw-{{VERSION}}-x64-Setup.exe` |
| インストールせずに使いたい（USB メモリなど） | `TekutekuDaw-{{VERSION}}-x64-portable.zip` |

ARM の PC では `x64` の代わりに `arm64` を選んでください。32 ビットの Windows には対応していません。

コード署名をしていないため、初めて開くときに「Windows によって PC が保護されました」と出ることがあります。**詳細情報** を押してから **実行** を押してください。
