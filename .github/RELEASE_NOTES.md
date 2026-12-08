## What's New in Quota Desk v1.2.0

### Multi-Account Tracking Across Every Provider
- **Claude Code Multi-Account & OAuth Switching:** Add and track multiple Claude accounts simultaneously via isolated browser sign-in (`claude auth login` with `CLAUDE_CONFIG_DIR`), active `~/.claude/.credentials.json` import, or `.credentials.json` file import. Encrypted credentials are stored in Windows DPAPI Vault, quotas refresh independently per account, `~/.claude` switches in one click, and portable encrypted `.ucbackup` files preserve Claude tokens too.
- **Multi-Account Antigravity Support:** Save multiple Antigravity accounts via **Live sync** (`Save as a new account` + optional Google email tag) as well as **Paste /usage & Manual Entry**, and refresh individual accounts without overwriting your other saved entries.

### Cleaner UI & Seamless In-App Updates
- **Single Non-Redundant Update Control:** Compact update status pill directly in the top header (`Download` → `↓ %` → `Installing…` → `Restart to update`) plus an **UPDATES** status card inside **Settings → General**, without duplicate inline banners.
- **Cleaner Empty States:** Removed the extra `grok.com/dashboard` link from the Cursor / Grok empty card so all four provider empty views stay uniform and uncluttered.
- **Inno Setup 6 Installer:** Automated per-user Windows installer (`Quota Desk Setup.exe`) with clean legacy upgrade migration and data preservation on uninstall.
