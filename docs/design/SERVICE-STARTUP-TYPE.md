# Service startup type

Services showed whether a service was running, but not whether Windows starts it automatically.

## Design

- The startup type follows the service name in each row's second line: Automatic, Automatic (delayed), Manual or
  Disabled, with "trigger start" when a Windows trigger can also start it. A new column would not fit the 600 DIP window.
- Properties and Copy details have a **Startup type** line for one service. A shared host lists the type beside each
  service.
- The value is read-only. WinMon asks the service manager for query access only and offers no way to change it.
- Types are read off the UI thread when Services opens and once a minute while it is live. They are not part of the
  one-second sample, because they rarely change and each service needs its own query.
- History omits the type. It is current configuration, not something recorded with the capture.
- A service that denies the query shows no type in its row and Unavailable in Properties.

## What landed

Everything above. `WindowsServiceStartup` shares its native declarations with the protected service check.
