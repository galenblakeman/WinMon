# Administrator network traffic scope

An elevated desktop can opt in under Settings → Process traffic to see received and sent bytes for verified process lifetimes across Windows accounts, including LocalSystem services. The preference lasts only for the current WinMon instance. Changing scope starts new client totals. If the installed service lacks the capability, Settings uses the existing signed service setup flow.

The protocol-1 status response advertises support for a host-wide subscription. The service requires its usual provisioned SID and checks the impersonated pipe token for active Administrators membership on both subscription and snapshot requests. Scope is bound to the connection lease. Ordinary subscriptions continue to receive rows and endpoint flows for their own account. The client checks the scope returned with each snapshot.

The shared ETW collector takes on other owners only while an authorized host-wide lease exists. It still requires verified process identities, and queue, coverage and lifetime bounds still apply. Previously observed bytes remain in the bounded in-memory collector ledger. Ordinary clients cannot read them. Desktop restart history and automatic captures omit host-wide readings. The elevated desktop can view its in-memory captures and explicitly export them.

The change landed in Settings, the desktop client, the authenticated network pipe, collector manager and ledger, with regression cases for lease cleanup, account isolation and restart history. Signed service deployment and native LocalSystem traffic on EC2 require separate acceptance.
