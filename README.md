# Danono Mic

Danono Studio 的麥克風控制程式（Windows）。用來取代 Maono PD200X 的原廠軟體，也能控制其他麥克風。非 Maono 官方產品。

## 下載

到 [Releases](https://github.com/danono-studio/Danono-Mic/releases/latest) 下載 `Danono_Mic_Setup_<版本>.exe`。只安裝給目前使用者，不需要系統管理員權限；安裝檔沒有數位簽章，Windows SmartScreen 可能會先擋一下。

## 功能

- **PD200X**：增益、靜音、耳機與監聽、降噪、壓縮器、限幅器、EQ、燈光、設定檔。
- **其他麥克風**：靜音、增益、音量表、錄音試聽、設為 Windows 預設。
- 按鍵通話、全域快捷鍵（預設皆未設定）、鎖定或閒置時自動靜音、自動校準增益、依程式切換設定檔。
- 系統匣常駐、內建更新。

## 自行建置

需要 .NET 10 SDK 與 Inno Setup 6。

```powershell
.\build.ps1
```

## 致謝

PD200X 的通訊協定參考 [letopg/pd200x-linux](https://github.com/letopg/pd200x-linux) 的 PROTOCOL.md。
