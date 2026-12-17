# Installing Advanced Sender Routing on Exchange

Install on **each Mailbox server** that processes this mail flow. Setup builds a .NET transport adapter against the Exchange DLLs on that machine. The package includes the x64 Rust engine. You do not need Cargo, Visual Studio or a separate web server.

**Plan a maintenance window.** Installing, repairing or removing the agent pauses mail processing on that node when Exchange Transport is running. On a pool of servers, take one node out of rotation at a time using your normal Exchange maintenance procedure. Verify mail flow before continuing. Test on a representative non-production server first. The version checks below do not certify every Exchange update.

## 1. Prepare the server

- Use local x64 Windows PowerShell 5.1 and .NET Framework 4.8 or later on Windows Server 2016 or later compatible with your Exchange build. Setup checks for an on-premises Mailbox role and an Exchange version in the 15.1 or 15.2 family (2016, 2019 or Subscription Edition). Use a release supported by Microsoft. Edge Transport, management-tools-only hosts and Exchange Online are outside this installation path.
- Sign in as an enabled AD domain user with local administrator privileges and permission to manage Exchange transport agents. Verify domain controller connectivity. On first installation, the **elevated Windows identity** becomes the first application administrator. Local accounts, machine accounts and SYSTEM cannot receive this initial grant.
- Extract the trusted release archive to a local folder that only administrators can change. Keep `Setup.exe`, both PowerShell scripts and the `setup`, `app` and `src` subdirectories together. Do not copy Exchange DLLs from another server. If policy blocks execution, obtain a package approved under your organization's signing and application-control policies.
- Before an upgrade, back up the existing application data and record the agent's enabled state and priority. Keep the prior release package. Close local management clients and pause configuration changes.

## 2. Check, then install

On Desktop Experience, open `Setup.exe` and choose **Check**, then **Install or update**. On Server Core, or for automation, run the following from the extracted directory in an elevated console. Check each exit code before continuing.

```powershell
.\Setup.exe /check /lang en
if ($LASTEXITCODE -ne 0) { throw 'Preflight failed' }
.\Setup.exe /install /lang en
if ($LASTEXITCODE -ne 0) { throw 'Installation failed' }
```

The check reads `MsiInstallPath` from `HKLM\SOFTWARE\Microsoft\ExchangeServer\v15\Setup` and reports the version of `Bin\ExSetup.exe`. Setup looks for **both** `Microsoft.Exchange.Data.Common.dll` and `Microsoft.Exchange.Data.Transport.dll` in `Public`, then `Bin`. It uses `%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe` to compile a staged adapter and tests the factory, XML and Rust engine in a separate process. The check sends no mail and restarts no services.

The install repeats these checks, deploys to `<Exchange root>\TransportRoles\agents\AdvancedSenderRouting` and registers `AdvancedSenderRouting.dll` for the Hub transport service. A new agent starts enabled at priority 1. An existing agent retains its enabled state and priority. Setup creates `RoutingService` under `NT SERVICE\RoutingService`. It preserves the running or stopped state of existing services and never force-kills Exchange processes.

For automation, add `/quiet` to an explicit action in an already elevated console. It suppresses output and UAC prompts. Use `/help` for syntax. Exit codes include `0` for success, `2` for invalid arguments or missing action on Server Core, `740` for missing elevation in unattended mode and `1223` for canceled UAC. Treat any nonzero code as failure and retry without `/quiet` for diagnostics.

## 3. Verify and assign access

Run these checks in the local Exchange Management Shell with the application administrator account.

```powershell
$root = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\ExchangeServer\v15\Setup').MsiInstallPath
$app = Join-Path $root 'TransportRoles\agents\AdvancedSenderRouting'
Get-Service MSExchangeTransport, RoutingService
Get-TransportAgent -TransportService Hub -Identity 'Advanced Sender Based Routing Agent' |
    Format-List Identity, Enabled, Priority
& "$app\RoutingCLI.exe" --status
& "$app\RoutingCLI.exe" --test 'sender@example.org' 'one@example.net,two@example.com'
```

Expect both services to be running on an active node. Confirm the role shown by `--status`. The test only simulates routing. Check a matching address, an unmatched address and an internal recipient using your own domains, then verify actual delivery with an approved test message and Exchange message tracking.

Open `RoutingManager.exe` on Desktop Experience or `RoutingCLI.exe` with no arguments on Server Core. Under **Access → Assign role**, grant a second trusted AD account or group `Administrator` access. Give operators `Reader` for inspection or `Editor` for routing rule changes. Application roles do not grant Windows or Exchange permissions.

For a new installation the rule list is empty, automatic alias detection is off and Exchange uses its normal routes. Define local domains, check the Send Connector address spaces, save a draft, test it, compare changes and publish. Publishing and configuration rollback do not require a transport restart. The agent checks for updates as messages arrive, at most once per second.

### Access and delivery

Readers can simulate messages and view both the routing and audit logs. Editors may also save, publish and roll back rules and aliases independently. Rolling back as an editor preserves the current global settings. Administrators control those settings, local domains, file logging, role assignments, HTTPS, connector creation and transport restart. The highest role assigned to a user or an enabled group in their Windows token applies. Changing role assignments invalidates web sessions.

The first enabled rule wins per recipient. The first matching recipient selects one message-wide alias. Specify an address space handled by an existing Send Connector. The legacy `validateProxyAddresses` option compares the current From domain to the alias domain without looking up AD proxy addresses. With `blockIfNoAlias` enabled, a mismatch skips alias replacement and routing continues. An unavailable native engine leaves standard Exchange delivery in effect.

The web form accepts `DOMAIN\user`. Idle sessions expire after 15 minutes, with a one-hour absolute limit. Creating a Send Connector and restarting transport require another password confirmation and the operator's own Exchange or Windows rights. The connector is an organization object with this server as its source. Restarting transport interrupts mail processing.

## 4. Data, logs and optional HTTPS

Setup keeps local data in `%ProgramData%\AdvancedSenderRouting`. Back up this directory with its access controls. Treat the logs as sensitive because they may include addresses.

| File or directory | Purpose |
| --- | --- |
| `routing-config.xml` | Active rules and settings. Existing data takes precedence over legacy XML next to the agent DLL. |
| `legacy-*.xml` | Original XML on migration. A custom legacy log path is replaced with the managed log directory. |
| `roles.json` | Application roles by domain SID. Upgrades and reinstalls retain these grants. |
| `Drafts`, `History` | Saved drafts and previous published configurations, created as needed. |
| `audit.jsonl` | Management audit trail. |
| `Logs\AdvancedSenderRouting.log` | Routing log when file logging is enabled. |

Check the Windows **Application** event log for `RoutingService` and `MSExchangeTransport` entries containing `AdvancedSenderRouting`. For recent file entries, run `RoutingCLI.exe --logs routing` or `RoutingCLI.exe --logs audit`.

**HTTPS is off by default.** Local clients use a Windows named pipe. For optional remote access, use **Server → Configure HTTPS** locally with both application and Windows administrator privileges. Choose a DNS FQDN, an unused dedicated port between 1024 and 65535 and a trusted server certificate for that name with its private key in `LocalMachine\My`. Limit firewall access to trusted management networks. Setup does not open a firewall port.

Equivalent elevated commands from the installed application directory follow. Replace the sample name and thumbprint with real values. The thumbprint is 40 hexadecimal digits without spaces.

```powershell
.\RoutingService.exe --web routing.example.org 8443 'REPLACE_WITH_CERTIFICATE_THUMBPRINT'
.\RoutingCLI.exe --status
```

Open the reported HTTPS URL and sign in with an assigned domain account. To disable remote access or replace the binding, run `.\RoutingService.exe --web-off` before configuring a new one.

## 5. Update, recover or remove

- **Upgrade or Exchange CU/SU.** After Exchange servicing finishes, run `.\Setup.exe /check` again. Use `/repair` to rebuild an existing installation against the local assemblies, or `/install` from the new package to upgrade. Verify registration, both services and mail delivery. If the check fails, review the reported server version, DLL paths, compiler output and configuration errors. Repair missing Exchange components through supported Exchange servicing.
- **Deployment failure.** Setup attempts to restore the prior application, registration and service state. Preserve the output, especially any `Rollback` warnings. Check service status and agent registration before returning the node to production. If restoration failed, keep the node out of rotation and use the known-good package and data backup. Temporary `.previous-*` directories are not durable backups.
- **Configuration failure.** Choose **History and rollback** to restore a published version. On reload errors the running agent keeps its last valid configuration. If no valid configuration has loaded, Exchange handles routing normally. Check the Application log and verify the corrected rules with a new test message.
- **Removal.** Run `.\Setup.exe /uninstall` from the extracted package. It removes the agent, management service, application files and the application's HTTPS binding. It retains data, roles and logs. A subsequent install reuses `roles.json`, so sign in with an existing application administrator account. The installing user receives no new grant when that file already exists.
