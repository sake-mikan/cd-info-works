# 外部アダプター
MusicBrainz、freedb日本語、CD Info Master、AccurateRip、エンコーダー、設定永続化の将来の実装先。
Phase 1A では Metadata/DiscIdentifiers に純粋な MusicBrainz / freedb ID 計算と登録 URI 生成を実装。
Phase 1B-1 では Metadata/MusicBrainz に GET 専用の IMetadataProvider 実装を追加。
通信間隔、再試行、応答検証、出典を保持したモデル変換をここに配置する。
ブラウザー起動・外部プロセス実行・混在 TOC の音声セッション推測はしない。
各プロバイダーはApplicationの契約を実装し、外部DTOをDomainへ変換する。
API endpoint・認証・version・rate limit・利用規約は実装前に確定する。
