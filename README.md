# Return to Range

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
