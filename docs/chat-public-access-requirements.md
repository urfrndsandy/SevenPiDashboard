# Requirement: `chat.7pi.in` for 7Pi Chat

**Goal:** 7Pi Chat must work from outside the office: staff laptops at home or travelling, and
the planned Android app on mobile data. Office and branch-office users are not affected; they
keep connecting to the chat server directly.

**Address used by the apps:** `https://chat.7pi.in:8443`
**Path:** internet → office router → **nginx on 10.10.1.156** (Ubuntu) → chat server **10.10.1.153:5443**

| # | What is needed | Why |
|---|---|---|
| 1 | A **static public IPv4 address** on the office internet line, directly reachable from the internet (not behind the ISP's carrier-grade NAT). | Phones and laptops outside the office need a fixed address on the internet to reach the chat server. |
| 2 | A DNS **A record** `chat.7pi.in` pointing to that public IP. | Apps connect by name, not IP. The free security certificate (Let's Encrypt) can only be issued for a name, and only if the name points straight to our network. |
| 3 | The name must point **directly** to our IP: not proxied (e.g. no Cloudflare orange cloud), no redirect, no CNAME. | A proxy or redirect sits in the middle of the encrypted connection. The chat app would reject it, and the certificate could not be issued. |
| 4 | **No IPv6 (AAAA) record** for `chat.7pi.in`. | The setup is IPv4 only. An IPv6 record would send some phones to an address that does not answer. |
| 5 | If the domain has **CAA** records, Let's Encrypt must be allowed. | CAA records decide which certificate authorities may issue certificates for the domain. Without this, the free certificate is refused. |
| 6 | Internet **TCP 8443** forwarded to **10.10.1.156:8443**, open to any source address. | This is the chat traffic itself, encrypted. nginx receives it and passes it to the chat server. It must be open to any address because phones and home connections change addresses constantly. |
| 7 | `http://chat.7pi.in` (port 80) must reach **nginx on 10.10.1.156**, **permanently**. | Let's Encrypt checks on port 80 that we own the name before issuing the certificate, and again at every renewal (about every 60 days). If it stops reaching nginx, the certificate expires within 90 days and outside chat stops. |
| 8 | nginx on 10.10.1.156 holds a **Let's Encrypt certificate for `chat.7pi.in` with automatic renewal**, and serves the site in `scripts/nginx/chat.7pi.in.conf` together with `scripts/nginx/sevenpi-chat-internal.crt`. | nginx shows the public certificate to phones and laptops, which they trust automatically. It also checks that it is talking to the real chat server before passing any traffic on. |
| 9 | The router must **keep the visitor's real IP address** when forwarding to nginx (no masquerade/SNAT). | nginx passes this address to the chat server, which uses it to block password-guessing from the internet. If every visitor appears to come from the router, that protection does not work. |
| 10 | **Tell us** if any of the above is not possible: for example no static IP, CGNAT, port 8443 already in use, or a second internet line. | Each has a workaround, but it changes the setup on our side. |

**Already handled on our side:** the chat server accepts connections from 10.10.1.156 and trusts
it, and only it, to report visitors' addresses.

**Not needed:** a purchased SSL certificate, a VPN for outside users, or any change to the
branch-office IPsec tunnel or office PCs.

**Please send back:** the public IP used, and confirmation that items 2–9 are in place (or which
ones could not be done).
