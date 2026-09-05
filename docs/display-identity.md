# Display identity (T004)

DisplayCore assigns a random GUID to a newly distinguishable endpoint and saves it before exposing it to consumers. The GUID is owned by DisplayCore: it is not a hash of a Windows path, display number, location, name, or model. Restoring the JSON registry restores the association; deleting it loses the associations.

## Architecture

Core defines `DisplayIdentity`, `DisplayIdentityEvidence`, `KnownDisplay`, `DisplayIdentityResolution`, `DisplayObservation`, and the pure `DisplayIdentityMatcher`. Its inputs are managed records with opaque provider keys; it references no Windows API or persistence library. Physical evidence, current connection evidence, and current topology/geometry are separate records.

Windows discovery still returns one entry per active CCD target, preserving geometry, orientation, refresh rates, primary state and diagnostics. It now joins each opaque monitor interface path through SetupAPI for instance ID, hardware IDs, container ID and the device's unique-ID capability. The isolated EDID reader validates the base block header, length, version, checksum and manufacturer before extracting manufacturer/product, descriptor serial, numeric serial and a diagnostic SHA-256 digest.

Application's `IdentityDisplayProvider` decorates native discovery. It opens an exclusive `IDisplayRegistryStore` session, reconciles the complete snapshot, saves the resulting registry, then returns resolved entries plus availability for every known display. Missing displays remain stored with unchanged last-seen time. Ambiguous endpoints do not update any candidate's evidence or last-seen time. Storage failure preserves the discovered display cards, adds a warning and returns identity `Unavailable` with no ID.

## Deterministic matching rules

Before scoring, contradictory nonempty manufacturer, product, descriptor serial or numeric serial rejects a candidate. Serial strings are case/whitespace normalized; zero, all-F and common unknown/default values are excluded. Both serial channels remain separate. If both are supplied and one contradicts, a matching value in the other cannot override the contradiction.

| Rank | Evidence | Confidence |
| --- | --- | --- |
| 4 | Manufacturer + product + a serial matching exactly one compatible active observation and one registry entry | Exact |
| 3 | Manufacturer + product + same instance marked unique by the device provider in both observations | Strong |
| 2 | Same device instance, or uniquely matching non-internal container + manufacturer/product | Probable |
| 1 | Model, EDID digest, shared container, or insufficient evidence | Ambiguous; never assign a stored ID |

The highest rank wins only if there is exactly one candidate and no equal/stronger competing active endpoint claiming it. There is no enumeration-order or GUID-order tie-break. Duplicate serials observed in the batch or registry cannot establish an Exact match; an independent device key can establish a lower-confidence match. Ties and insufficient distinguishing evidence yield a null persistent ID, an explanation and the candidate IDs. Do not use unresolved or Probable matches for unattended restoration of future user state.

Identical models with distinct serials retain their IDs even when their ports, adapters and enumeration order are swapped. Serialless models with different instance IDs can be recognized only as Probable unless the provider marks the instance unique. If those device keys change, model equality alone yields Ambiguous. Two completely indistinguishable first-time observations get no physical identity assigned. A lone observation with no useful evidence can be registered as New/Insufficient, but subsequent observations remain unresolved rather than repeatedly adding guesses.

Strong serial proof can follow an endpoint across direct HDMI, docks, DisplayPort and other routes. Instance/container IDs are connection-dependent on some drivers. Internal panels often share the machine container, so that container cannot prove panel identity. Names, enumeration IDs, source/target IDs, LUIDs, resolution, orientation and desktop position are never match inputs. No vendor, product class, or current-machine special cases exist.

`Exact` means uniquely matching reported evidence in this registry and snapshot, not independently authenticated hardware. Firmware, projectors, TVs, receivers, virtual endpoints, EDID emulators and docks can omit, duplicate or substitute serials. An unseen duplicate serial or serialless identical replacement on the same port cannot always be detected. Numeric serials are firmware claims too. Evidence degradation lowers confidence; previous serial evidence is retained when a weaker observation matches, so temporary missing metadata cannot erase later contradiction checks.

## Windows evidence contracts and limits

- [SetupDiOpenDeviceInterface](https://learn.microsoft.com/en-us/windows/win32/api/setupapi/nf-setupapi-setupdiopendeviceinterfacew) resolves the CCD monitor interface without parsing its symbolic name. [SetupDiGetDeviceInterfaceDetail](https://learn.microsoft.com/en-us/windows/win32/api/setupapi/nf-setupapi-setupdigetdeviceinterfacedetailw) supplies the associated device info, including its documented query-only insufficient-buffer behavior.
- [SetupDiGetDeviceInstanceId](https://learn.microsoft.com/en-us/windows/win32/api/setupapi/nf-setupapi-setupdigetdeviceinstanceidw), [SetupDiGetDeviceRegistryProperty](https://learn.microsoft.com/en-us/windows/win32/api/setupapi/nf-setupapi-setupdigetdeviceregistrypropertyw) and [DEVPKEY_Device_ContainerId](https://learn.microsoft.com/en-us/windows-hardware/drivers/install/devpkey-device-containerid) provide device instance, PnP hardware IDs, capabilities and container information. Driver uniqueness is evidence, not a guarantee.
- Windows has no universal EDID binary device property. `WindowsIdentityEvidenceReader` alone reads the monitor driver's `EDID` value from the hardware key returned by [SetupDiOpenDevRegKey](https://learn.microsoft.com/en-us/windows/win32/api/setupapi/nf-setupapi-setupdiopendevregkey). It requests read-only access and never constructs an `HKLM\\...\\Enum` path. This is a driver-storage fallback, not a guaranteed API for every endpoint. Missing, denied or invalid data generates diagnostics and reduces evidence rather than dropping the endpoint. WMI's monitor ID class was considered but is not universally available for indirect endpoints and would require another provider/join and dependency.
- [EDID overrides](https://learn.microsoft.com/en-us/windows-hardware/drivers/display/overriding-monitor-edids) can change reported identity. If an `EDID_OVERRIDE` key exists, this implementation conservatively excludes EDID serial evidence and warns. Base-block hashes are diagnostic/model evidence only; EDID extension parsing and serial authentication are out of scope.

## Storage and safety

Per-user file: `%LOCALAPPDATA%\DisplayCore\displays.json`. Schema version 1 contains `Displays`: GUID, friendly name, physical evidence, confidence, first/last seen and last connection. Source/target IDs and adapter information are stored only as connection history, never identity keys. No wallpaper/profile state or database is introduced. Hardware identifiers are local personal device data; they are not uploaded.

An exclusive `.lock` file handle spans load, reconcile and save, preventing lost updates across app instances. Lock contention retries for up to about two seconds, then reports a warning. Save serializes to a unique temporary file in the same directory, flushes to disk, and uses `File.Replace` with a `.bak` previous generation (or `File.Move` for first creation). A cancellation or write failure does not expose a newly generated ID. The destination is never deleted first. Crashes release locks; orphan temporary files are ignored.

Invalid JSON, unsupported schema, invalid/duplicate IDs, bad timestamps and excessive registry size are rejected without rewriting the original. The backup is intentionally not loaded silently because reverting identity history can misassociate future user state. Recovery requires inspecting/preserving the damaged file and selecting an appropriate backup. Atomic replacement protects process-crash consistency; no software promises survival of all filesystem/device failures. Ambiguous/unavailable snapshots do not prove a physical display is absent: `IsAvailable` means currently resolved, not a separate hardware-presence claim.

## Validation

Run the README's normal solution restore, Debug build and test commands. Core fixtures cover repeated observation, reconnect, topology/connection changes, generic endpoint types, missing evidence, identical models, duplicate serials, conflict rejection, ranking, ambiguity and retention. Platform tests cover EDID validation, registry reload/replacement/backup, corruption/schema rejection, cancellation, concurrent sessions, and application behavior on storage errors. Existing T003 tests remain unchanged.

Live test evidence and screenshots are kept locally under ignored `artifacts/t004-*`; they contain raw machine identifiers and are not shipped in the repository. A polling probe records physical topology transitions; this is separate from the app's automatic notification refresh. Synthetic messages verify the notification path but cannot substitute for unplug/replug. See the local verification report for observed IDs, field changes and any outstanding hardware checks.
