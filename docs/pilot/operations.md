# Shifa Operations: pilot runbook

**For:** reviewers, finance and support. **App:** Shifa Operations (admin console).

## Reviewing applications (Approvals)
Tabs: Pharmacies, Doctors, Labs. Filter chips: To verify, Changes requested, Live, Suspended, Not approved.
1. Open **Documents** on the card. Opening a document is recorded in the audit log.
2. Check the licence with the issuing body (CAC, PCN, MLSCN, MDCN). Do not approve on the document alone.
3. Choose one:
   - **Approve**: tick that you checked the licences. They are texted and go live.
   - **Request changes**: write what is wrong (the applicant reads your words) and tick the documents to resend. Status becomes "Needs changes".
   - **Turn down**: reason required; the applicant is texted. It is final unless you press **Reopen** on a mistake.
4. A card also shows the applicant's **payout account**. If it says the name differs, decide: **Accept account name** (money starts settling to it) or leave it (money stays with Shifa).

## Riders
- **Register a rider** by phone number. Check their documents (click the row). Suspend if needed; they are locked out within 30 seconds.
- A rider's bank shows as "Bank ••1234 (name differs)" when the account name does not look like theirs. Ask them, then **Accept account name**. A payout to a rider with an unaccepted name is refused.
- **Rider pay:** record a payout with a unique reference. Paystack Transfers must be enabled for this to send money.

## Every morning (10 minutes)
| Check | Where | Action |
|---|---|---|
| Applications waiting | Approvals | Decide within one working day |
| Approved vendors with no payout account | Approvals cards, Earnings follow-up | Nudge them; their money is held by Shifa |
| Riders with a differing bank name | Riders | Confirm, then accept |
| Failed events and webhooks | Failed events, Payments | Retry or escalate |
| Reconciliation issues | Finance | Resolve each, note why |
| Open disputes and failed refunds | Disputes, Refunds | Refund with a note the customer reads |
| Orders waiting to return after failed delivery | Overview | Follow up with the rider and pharmacy |

## Support basics
- Find an order from Support: it shows delivery and money together.
- Refunds need a note for the customer.
- Never share a patient's health information in chat or SMS. Use the order or consult id.
- Everything you do is written to the audit log.
