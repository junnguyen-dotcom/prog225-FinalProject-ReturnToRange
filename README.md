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
