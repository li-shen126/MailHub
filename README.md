# MailHub · 多邮箱聚合管理

一个轻量的 Windows 11 风格桌面客户端：把多个邮箱（Outlook / Gmail / QQ / 163 / 126 / Yahoo / iCloud / 任意 IMAP）汇总到一个统一收件箱里，本地缓存、离线可读，密码用 Windows DPAPI 加密保存。

- UI：**WinUI 3**（Windows App SDK）+ Mica 材质 + 系统深浅色跟随

- 缓存地址
```
%LOCALAPPDATA%\MailHub\
├── mailhub.db        账号 / 邮件 / 设置
├── logs\mailhub.log  运行日志（>2MB 自动清空重建）
└── cache\raw\        导出「原始邮件」时的临时文件
```

运行环境：

- **.NET 8 Desktop Runtime**
- **Windows App Runtime 1.7 或 2.x**（[下载](https://learn.microsoft.com/windows/apps/windows-app-sdk/downloads)）
解压后双击 `MailHub.exe` 即可

注意 因为微软应用注册问题 暂不提供微软outlook邮箱登录 软件内预留注册页面 还有具体解决方案
