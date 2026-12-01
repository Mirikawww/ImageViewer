# Windows 打包

需要 .NET 10 SDK、PowerShell 7 和 WiX Toolset 5.0.2。

```powershell
dotnet tool install --global wix --version 5.0.2
wix extension add WixToolset.UI.wixext/5.0.2
.\Packaging\Build-Portable.ps1
.\Packaging\Build-Msi.ps1 -PublishDir .\artifacts\publish\win-x64 -OutputDir .\artifacts
```

MSI 和便携 ZIP 输出至 `artifacts`。旧 Inno Setup 安装版需先卸载，个人设置会保留。`Build-Installer.ps1` 可使用 Inno Setup 7.1.1 重建旧式安装包。

更新格式时，同步 `LumaFrame.iss` 与 `ImageDecoder.Extensions`，再用安装了 Pillow 的 Python 运行 `Packaging/generate-file-icons.py`。
