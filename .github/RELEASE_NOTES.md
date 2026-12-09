## What's New in Quota Desk v1.2.1

### Fixes & Improvements
- **Single Active Antigravity Account:** Fixed an issue where every saved Antigravity account showed a green `✓ Active` badge simultaneously. Quota Desk now tracks one active Antigravity account at a time (auto-selecting your most recently synced account on upgrade), lets you switch which one is marked active via **Set Active**, separates each account's Gemini/Partner pair visually, and refreshes only the active Antigravity account on unscoped top-bar refresh.
- **Full-Width Responsive Maximized Layout:** Removed the hardcoded `1240px` max-width cap on the header and dashboard content so maximizing Quota Desk on wide monitors fills the window smoothly without giant blank side margins, scales Cards up to 4–5 columns (with paired `4 / 2 / 1` columns for Antigravity Gemini+Partner cards), and aligns the `Status` column cleanly at every viewport width.
- **More Reliable Antigravity CLI Sync:** Extended the `agy usage --json` wait timeout to prevent premature timeouts on slower responses.
