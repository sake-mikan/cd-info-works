# Windowsアダプター
ICdDriveService の Windows 実装。ISecureRipper は未実装。
WindowsCdDriveService は IWindowsCdDeviceAccess を注入可能で、自動テストは模擬実装だけを使用する。
NativeWindowsCdDeviceAccess は READ_TOC_EX/MSF、SafeFileHandle、P/Invoke を隔離し、
SupportedOSPlatform 属性と生成時の OS チェックを持つ。TFM は純粋パーサの再利用のため net10.0。
WindowsTocParser はデバイス操作をせず、返却長・MSF・曲番号・lead-out と Audio/Data を検証する。
同期 IOCTL は途中中断できず、CancellationToken は操作前後で確認する。詳細は docs/PHASE1A.md。
macOSは別のPlatform.MacOSアダプターを追加し、Domain/Applicationを再利用する。
