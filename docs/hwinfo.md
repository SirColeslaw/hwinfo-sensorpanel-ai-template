# HWiNFO: license limit, REST API, autostart

## Versions

- The REST API server was introduced in the 8.61 beta series and reached the stable branch with 8.70 (December 22, 2026).
- The reference panel was developed with 8.61 beta builds 6125 and 6130. Behavior may differ in later versions.

## The 12-hour limit without a license

| | Without license | HWiNFO Pro |
|---|---|---|
| REST API server | Limited to 12 hours | No 12-hour limit |
| Shared Memory | Same 12-hour limit | No 12-hour limit |
| Commercial use | 14-day evaluation only | Depends on the license type |
| Good for | Trying it out, gaming sessions, PCs that are off overnight | Panels that are always on |

What this means for the panel:
- The limit applies to the API server, not to HWiNFO as a whole.
- When the API is gone, the helper shows a banner, dims the panel and freezes the last values. The helper's own data (clock, ping, free disk space) keeps working.
- The server is started in HWiNFO > Sensors > Remote Center > API > Start.

**Not verified:** HWiNFO's announcement does not say what exactly happens after 12 hours, or whether clicking Start is enough or HWiNFO must be restarted. The reference PC has a license, so this was never tested there. Reports are welcome.

Sources:
- https://www.hwinfo.com/forum/threads/hwinfo-rest-api-local-web-server.11402/
- https://www.techpowerup.com/355134/hwinfo-can-now-serve-sensor-readings-to-phones-and-tablets-over-your-network
- https://www.hwinfo.com/ (editions and license terms)

## Endpoints

| Call | Purpose |
|---|---|
| `GET /api/sensors/read` | Live values, only those active in the API filter |
| `GET /api/sensors/sdb` | All sensors with units and flags |
| `POST /api/sensors/filter/apply` | Set the API filter, `Content-Type: text/plain` |
| `POST /api/sensors/filter/reset` | Reset the API filter |
| `GET /api/ping` | Timestamp |

- `/read` can take more than 2 seconds. Use a timeout of 5 seconds or more for manual tests.
- With HWiNFO set to German, `/read` returned German names while `/sdb` stayed English. Set HWiNFO to English.
- If the filter gets lost, far more values arrive. The helper notices this (`FilterMaxValues`) and sets the filter again.

## Autostart

Observed with 8.61-6130:
- HWiNFO saves the server state on exit and restores it on the next start, but only once the sensor module loads.
- `SensorsOnly=1` in `HWiNFO64.INI` loads the sensors right away. The API was then available about 4 seconds after start, without a click.
- The server must be running when HWiNFO is closed, otherwise it stays off next time.
- Edit the INI only while HWiNFO is closed, because HWiNFO rewrites it on exit. This needs administrator rights.
- Newer versions also have command-line options for the server. Check the current HWiNFO documentation.

Autostart does not remove the 12-hour limit.

## Saving load

Disable sensor groups in HWiNFO that the panel does not use. On the reference PC, HWiNFO's own CPU load then dropped to about 0.1 %.
