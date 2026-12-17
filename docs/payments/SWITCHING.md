# Switching the payment provider

Shifa can take payments and pay out through **Paystack** or **Flutterwave**. The **platform admin** chooses which one is on, in the operations console: **Payments → Provider**. Finance staff cannot see or change it.

## What you need first
- The provider's API keys, **entered in the console**: Payments → Provider → API keys → *Add keys*. Paste the secret key (Paystack `sk_…`, Flutterwave `FLWSECK…`, never the public key). For Flutterwave also enter a webhook secret hash (press *Generate*, then paste the same value on the Flutterwave dashboard). Each key is checked with the provider before it is saved, stored encrypted, and only its last four characters are ever shown again. Keys in the server's settings work too; a key saved in the console wins over them. The console only offers a switch to a provider that has working keys.
- Copy each provider's **webhook address** from the same card (the copy button) into its dashboard.
- On the provider's dashboard: the webhook URL, the webhook secret (Flutterwave), the transfers switch, and (Flutterwave) the server's IP addresses whitelisted. KYC complete.
- A quiet moment. It is safe at any time, but fewer open checkouts means less to explain.

## How to switch
1. Open **Payments → Provider**. The card shows which provider is on, when it was switched, and what a switch leaves behind (open checkouts, refunds in progress).
2. Press **Switch to …**, read the list, tick the box, confirm. It is recorded in the audit log with your name.
3. If the screen now says **N vendor payout accounts belong to the other provider**, press **Re-link vendors**. Each vendor's split account is recreated at the new provider from the bank account they already confirmed. Any that fail are listed with the reason (usually the provider refusing the account); they stay held by Shifa until fixed.
4. Place one small real order and pay it, then check **Reconciliation** the next morning.

## What happens to money in motion
| Thing | After the switch |
|---|---|
| A checkout already opened | Finishes on the provider that opened it (the return page and webhook check with that provider) |
| A refund already sent | Is confirmed by the provider that took the money |
| A refund requested later for an old payment | Goes back through the provider that took it |
| A rider payout transfer already started | Is looked up (and never sent twice) on the provider it started on |
| Late webhooks from the old provider | Still accepted, checked by that provider's own signature rule |
| New checkouts, new payouts, vendor accounts, bank lists | Use the new provider |
| Daily reconciliation | Checks both providers for the day and adds them together |

## What does not carry over, by design
- **Saved cards** belong to the provider that tokenised them. After a switch customers' old cards disappear from their list for refills; they save a card again at the next payment. (Flutterwave: a saved-card refill asks the customer to authenticate unless Flutterwave has enabled NOAUTH for you.)
- **Bank direct debit** is a Paystack feature; with Flutterwave on, the app offers cards only.
- **Riders' bank accounts** saved on the old provider cannot be paid through the new one. The payout is refused with a clear message and the rider adds their bank account again (the app prompts them). Operations does not need to do anything else.
- **Vendors with a manually pasted subaccount code** (an approval override) and no payout account in the app are not re-linked; their payments are held by Shifa until they add an account.

## Changing or removing keys
- **Replace keys** on the same card (for example when moving from test to live keys, shown by the *Test mode* badge). It takes effect on the very next call. Replacing only the Flutterwave key keeps the saved webhook secret.
- **Remove saved keys** deletes what was saved in the console and falls back to the server's settings, if any. The provider that is switched on cannot lose its last keys: switch first.
- If the provider is down when you save, nothing is saved and you are told; try again.
- If a key leaks, replace it on the provider's dashboard first, then enter the new one here. Every change is in the audit log with the key's last four characters (never the key).

## If something looks wrong
- Switch back the same way. Nothing is lost: each record keeps its provider.
- **Failed events** and **Webhooks → failed** list anything the system could not process.
- A payment that shows as paid at the provider but not in Shifa appears in **Reconciliation** as `missing_locally`.
