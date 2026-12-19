# 開発メモ

## 2026-12-19

- サンドボックス内では NuGet の名前解決が失敗したため、許可された環境で PDFsharp を復元した。
- サンドボックス内の `dotnet --info` では Service Control Manager へのアクセスが拒否された。SDK 自体は利用できた。
- `dotnet build --no-restore` は成功し、`dotnet run --no-restore` で hPDF のウィンドウが列挙された。Computer Use による画面取得は `Computer Use was not approved to use hpdf` と拒否されたため、主要操作の UI 動作は未確認。専用アプリアイコンは保留。
- リボンの配置変更時、実行中の hPDF が EXE を使用していたため通常の出力先へのビルドは失敗した。`dotnet build --no-restore -p:OutDir=bin\verify\` は成功。タイトルバー内のタブのクリックとドラッグ領域は実画面で未確認。
