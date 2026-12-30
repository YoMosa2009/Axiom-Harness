# Yardcat Privacy Policy

*Last updated: 2026-12-29*

Yardcat, formerly Axiom, is built local-first. Your conversations, files, settings, and third-party API keys stay on your computer unless you send a prompt to a cloud provider, use web search, or connect an integration or a server of your own.

## 1. Local Desktop Data
- **Stored only on your computer:** chat history, Workplace sessions, Persona memory, your own API keys, connector OAuth tokens, and preferences. The folder is `%LOCALAPPDATA%\Axiom` on Windows, `~/Library/Application Support/Axiom` on a Mac and `~/.local/share/Axiom` on Linux (`Axiom-Dev` in debug builds).
- **Keys and sign-ins** are encrypted with Windows DPAPI, or kept in the Mac keychain or your Linux desktop's keyring. On Linux without a keyring they stay in memory only until you close Yardcat.
- **Remote Control:** off until you turn it on in the Workplace. Your phone then talks directly to your computer in your own network, encrypted with the key in the code you scan. Nothing goes through our servers, and it ends when you turn it off or close the app.
- **Persona notes:** saved only on your computer. When **Let Normal Chat use these notes** is on (the default) and you chat with a Cloud or Hybrid Local model, the notes are sent with your message like the rest of the conversation. Turn it off in Persona to keep them local.
- Yardcat includes no advertising SDKs or third-party behavioral analytics trackers.

## 2. Anonymous Diagnostics (on by default, can be turned off)
To find and fix crashes, Yardcat sends anonymous diagnostics to the Yardcat gateway. Turn it off anytime in **Settings → General → Diagnostics**; turning it off also deletes anything not yet sent.
- **Sent:** a random install ID (not linked to an account or email), the app and system version, error and crash reports (the error type, the method names in Yardcat's code where it happened, and the error message with keys, file paths, emails, web addresses and quoted text removed), and usage counts such as how often Chat or Workplace is used in each mode (Local, Hybrid Local, OpenRouter, Yardcat Cloud) and which effort level.
- **Never sent:** your prompts, replies, chats, files, Persona notes, API keys, account details, or file names.
- **Storage:** reports are kept for up to 90 days. The gateway does not store IP addresses.

## 3. Optional Yardcat Cloud Subscription Data
If you sign in to **Yardcat Cloud** in Settings → Cloud AI:
- **Account & Sign-In:** We store your email address, salted hashes of email verification codes, session tokens (expired automatically after 30 days), and any generated recovery key hash so you can sign in and restore your subscription.
- **Payments:** Checkout and card details are processed directly by **Stripe** (`checkout.stripe.com` and `billing.stripe.com`). Yardcat never sees or stores your full card number; we store only the Stripe customer identifier, active subscription period timestamps, billing status, and aggregated micro-USD usage totals per request/window.
- **Prompts & Attachments in Cloud Mode:** Prompts, attached images, and enabled tool payloads sent through Yardcat Cloud are forwarded to the configured upstream inference provider (DigitalOcean via OpenRouter or configured upstream endpoint) solely to generate your response and settle exact request cost. **Prompts and responses are not stored in the subscription account database.**
- **Free trial:** If you start the free trial, the gateway stores one-way hashes of your email address (with "+tag" aliases folded) and of a one-way hash of your computer's machine ID, so each person and computer gets one trial. The raw machine ID never leaves your computer, and neither hash can be turned back into it.
- **Claiming a trial spot on yardcat.app:** The page sends the email address you type to the gateway, which mails you a code and keeps one-way hashes of the address and code. The hash of the address is kept with your spot; codes expire after 15 minutes. To keep bots out, that page loads Cloudflare Turnstile, which processes technical data about your browser under [Cloudflare's privacy policy](https://www.cloudflare.com/privacypolicy/).
- **Backups:** Account and ledger databases are backed up periodically for disaster recovery with temporary email codes, session tokens, and checkout locks scrubbed from snapshots.

## 4. Bring-Your-Own-Key (OpenRouter), Hybrid Local, and Connectors
- **OpenRouter / Custom Endpoints:** Requests go directly from your computer to the endpoint you configured under that provider's own privacy policy.
- **Connectors (Google / GitHub / Todoist):** Only activated when you click **Connect** in Settings → Connectors and grant consent. Tokens are stored as described in section 1 and only shared with tools you invoke.
- **Your own MCP servers:** nothing is sent until you add one. A tool call sends what the model wrote for it to that server, under that server's own privacy policy, and its answer goes to the model you use.

## 5. Other Connections
- **Web search:** when you turn it on, or a message asks for something current or to be looked up, the search words go from your computer to DuckDuckGo, Bing or Google News, and pages from the results may be read from their sites.
- **Updates:** Yardcat asks GitHub for the newest release when it starts and every few hours while it is open.
- **Downloads:** models you choose to download come from Hugging Face.
- **Code and commands:** Python, Java and commands that the model runs can use the network.

## 6. Data Removal & Contact
- Remove local data anytime via **Settings → General → Reset all local app data**.
- Sign out or manage subscription billing anytime in **Settings → Cloud AI**.
- Questions or privacy requests can be submitted via [github.com/YoMosa2009/Axiom-Harness](https://github.com/YoMosa2009/Axiom-Harness) or [github.com/YoMosa2009/Axiom-Harness/security](https://github.com/YoMosa2009/Axiom-Harness/security).
