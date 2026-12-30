# 8. Access token in memory, refresh token in a cookie

**Decision.** The access token is short-lived and kept in a JavaScript variable. The refresh token is in an `HttpOnly`, `SameSite=Strict` cookie, is stored only as a hash, and works once. If a used one comes back, the whole session family ends.

**Why.** Anything in `localStorage` can be read by any script that gets into the page. A single-use token turns a theft into something we can detect. The usual gap is two requests arriving together, so one conditional `UPDATE` decides who wins.

**What it costs.** Reloading the page needs one refresh call. Two tabs must take turns, which [auth.ts](../../web/src/app/core/auth.ts) does with a browser lock. If the network drops the answer to a refresh, the person must log in again. An access token stays valid until it expires, even after logout.
