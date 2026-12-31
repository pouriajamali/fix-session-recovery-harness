# FIX Session Recovery Harness 0.1.0-preview.7

[Pouria Jamali](https://github.com/pouriajamali) added a fixed loopback fixture
for an interrupted peer-to-engine resend. Preview 7 is distributed as source
with a SHA256 checksum. Preview 6's split native downloads remain available
for that version.

## Upgrade from preview 6

1. Download the preview 7 source ZIP and `SHA256SUMS.txt` from the
   [release](https://github.com/pouriajamali/fix-session-recovery-harness/releases/tag/v0.1.0-preview.7).
   Compare the archive digest against the listed digest using `Get-FileHash -Algorithm SHA256`
   on Windows or `sha256sum -c SHA256SUMS.txt` in a POSIX shell. The release tag
   identifies the source and links to the signed commit.
2. Extract into a new directory. Use SDK 11.0.100 and the commands in the
   [quickstart](../README.md#quickstart). Keep existing output directories
   and stores as evidence for their original runs.
3. Use `demo` for the unchanged four-case report contract. Use
   `interrupted-resend` for the added experiment. It uses the same top-level
   report schema with a single scenario and adds a hashed `recovery.json`
   artifact for that scenario.

## Fixture and evidence

The peer sends News 5 ahead of 2 and observes a ResendRequest beginning at 2.
The worker sends a TestRequest after it observes the News 2 callback. The peer
uses that acknowledgment to drop the first socket while the resend interval
is outstanding. The worker then stops cleanly.

The parent takes exclusive store handles and reads the pinned FileStore
sequence record directly. It compares that record with the worker's report
and the sequence observed on the wire. A second worker starts on the same disk
store with the persisted sequence numbers. Logon at 3 uses sequence 3,
and News 7 arrives before 4. The second request begins at 4. A replay of 2
carries `PossDupFlag=Y` and `OrigSendingTime`. The `SequenceReset` with
`GapFillFlag=Y` advances from 4 to 5 over the fixture's administrative slot.
Application recovery still needs News 5 and 6 and the queued News 7.

`recovery.json` contains the independently read sequence counters at both
stops, both resend requests, the frame split between connections, the fixed
application expectation, missing News at the disconnect and at completion,
and identities with repeated callbacks. The missing list at disconnect is
relative to the full fixture and includes News first sent after reconnect.
The final next-target value is 10 after processing Logout 9.

All inputs are synthetic News and FIX administrative messages. This experiment
covers socket loss, a clean process stop and reopening the local store. It
does not generalize to abrupt process death, power loss, exactly-once
application effects outside the fixture, live order flow or counterparty use.
