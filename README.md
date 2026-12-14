# Return to Range

## Route 2 API

These endpoints use the existing bearer-token scopes:

| Method and endpoint | Scope | Purpose |
| --- | --- | --- |
| `PUT /api/rovers/{id}/home` | `rover.admin` | Set the stopped rover's current estimated pose as home. |
| `GET /api/rovers/{id}/pose` | `rover.read` | Get estimated coordinates, heading, home, and straight-line distance from home. |
| `GET /api/rovers/{id}/trail` | `rover.read` | Get the recorded poses since home, including return travel. |
| `POST /api/rovers/{id}/return` | `rover.drive` | Ask the last driver or an admin to start a return. |
| `GET /api/rovers/{id}/return-settings` | `rover.read` | View the running settings and whether automatic and manual return are enabled. |
| `PUT /api/rovers/{id}/return-settings` | `rover.admin` | Change the running quiet time, power, and home radius. |
| `GET /api/returns` | `rover.read` | View all drivers' return attempts, reasons, estimated return distances, and outcomes. |

`rover.admin` also requires the admin role. Example settings body:

```json
{ "quietTimeSeconds": 5, "returnPower": 20, "homeRadiusCm": 2 }
```

Quiet time and radius must be positive; power must be from 10 to 100. Settings
last until the API restarts. The PUT endpoint cannot enable automatic return;
it requires the automatic watchdog to already be enabled in the configuration.
The GET response's `enabled` field describes the automatic watchdog, while
`manualEnabled` describes the separate manual-return permission.

The real rover was tested, but unstable connections and inaccurate turning
prevented reliable return-to-home operation. The project will be demonstrated
using the simulator. The real-rover configuration includes automatic and manual
return, but neither is verified to work reliably on the physical rover.

Its provisional pose values come from short drive and turn tests: the two equal
side speeds assume similar motor response, and the effective steering width is
not the physical wheel spacing. Before any physical return, supervise the rover
in a clear area with an independent power stop ready. These estimates and the
front sensors do not guarantee the path or a physical stop is safe.

`Watchdog:ManualReturnEnabled` explicitly controls manual return. When omitted,
manual return follows the existing automatic-watchdog setting for compatibility.
Both modes require calibration. When the automatic watchdog is disabled, return
settings cannot be changed through the PUT endpoint.

Manual returns require a connected, calibrated, manual-enabled rover and fresh, clear
front-sensor readings. A manual request stops the current drive before checking
the route and sensors, even if the return is then rejected. A `202 Accepted` response means the return task was
started, not that the rover reached home or physically received a command;
check `/api/returns` for its outcome. Pose, distance, and arrival are
estimates, not physical measurements. Older history entries do not have a
reason or distance and show those values as `null`. Home and the active trail
are reset when the API restarts; the history is retained.

## Extension proposal: return notification feed

Add an API notification feed so a driver can see what happened while they were
away. Each automatic return produces a start notification and a finish
notification with its outcome. Drivers can mark their own notifications as read
and request only unread notifications. Read status persists across API restarts.

The feed uses the existing return history, but adds per-driver read tracking;
notifications already in the history begin as unread. It requires the
`rover.read` scope and does not change rover movement.

- `GET /api/notifications?unreadOnly=true`: list the signed-in driver's unread
  notifications. Omit `unreadOnly` to list all of that driver's notifications.
- `POST /api/notifications/{returnId}/{event}/read`: mark the driver's `started`
  or `finished` notification as read. Repeating the request is safe.

The client polls the API; this extension does not send push notifications.

### Trying the feed

1. Restart UserApi and sign in with a token containing `rover.read`.
2. Drive through the API and wait for an automatic return, then open
   `GET /api/notifications` in Swagger. The response includes a `returnId`,
   `event`, `outcome`, and `isRead` for each notification.
3. Use the `returnId` and `event` from a notification with
   `POST /api/notifications/{returnId}/{eventName}/read`. A successful request
   returns HTTP 204.
4. Request `GET /api/notifications?unreadOnly=true` to see what remains unread.

The original driver sees their own notifications. The API stores read receipts
in `API\UserApi\Data\notification-reads.jsonl`; it keeps return events in the
existing `return-history.jsonl`.

## Extension proposal: camera breadcrumbs

While a calibrated rover is driven through the API, use its estimated pose to
track distance along the outbound trail. At each estimated metre, save a recent
camera frame with its position and distance. Expose a list and image download
through the API using the `rover.read` scope, so a client can review the way
home. Automatic return movement does not create breadcrumbs.

The pose and distance are estimates, not measured physical positions. If no
recent camera frame is available or a picture cannot be saved, report the
missed picture instead of claiming it was captured. This feature does not
change the rover's movement or guarantee a safe return.

The API starts its shared camera reader when a calibrated rover receives a
drive command. Saved pictures and metadata are kept in
`API\UserApi\Data\breadcrumbs`. Missed counts and the last error are kept in
memory and reset when UserApi restarts.

### Trying camera breadcrumbs

1. Restart UserApi, start the simulator or connect the rover, and authorize
   Swagger with a token containing `rover.read` and `rover.drive`.
2. Send drive commands through the API until the **estimated outbound distance**
   reaches at least 100 cm. The simulator's keyboard controls do not update
   the API's pose estimate.
3. Use `GET /api/rovers/{id}/breadcrumbs` with the rover ID. Its response
   contains saved picture IDs, positions, estimated distances, and any missed
   capture count or camera error.
4. Copy a picture's `id` into
   `GET /api/rovers/{id}/breadcrumbs/{breadcrumbId}/image` to view or download
   that JPEG. Both endpoints require `rover.read`.

The API saves a picture from the latest camera frame only if it is at most two
seconds old. The photo location is the pose at the sample that crossed the
metre boundary, so it may be slightly beyond exactly 100 cm. The camera reader
remains active until the rover disconnects or UserApi stops.

## Drive and stop responses

Drive requests return HTTP 503 when the rover is disconnected. Stop requests
still clear the API's local motor state, but return HTTP 503 if the rover is
disconnected. When connected, a successful stop response contains
`stopRequested: true`; it does not confirm that the physical rover stopped.
