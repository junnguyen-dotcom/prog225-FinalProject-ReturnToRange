# AI assistance log

This log summarizes the available Route 2 project conversation through the
breadcrumb snapshot test. Questions and responses are paraphrased and grouped
by topic; it is not a verbatim transcript. Earlier conversations not available
in this session are not included. No passwords, tokens, or private test data
are recorded.

The tool used throughout was **GitHub Copilot in the Copilot app (Auto mode)**.
Unless stated otherwise, "Changed" describes code Copilot generated or modified;
the user reviewed and tested the work. Test results are reported as observed,
not as proof that the physical rover is safe or correctly calibrated.

## Route 2 planning and testing approach
- **Tool:** GitHub Copilot.
- **Asked:** Explain how the project works and implement minimum Requirements 1–8 one step at a time; identify the classes being changed and add explanatory comments. Should each requirement be tested immediately or only after everything is finished?
- **Got:** An incremental approach: test each requirement as it is added, then perform a broader end-to-end check. A successful build alone does not establish correct rover behavior.
- **Changed:** Work was split into the numbered requirements; comments in new code identify the requirement or extension where applicable.
- **Files:** `API\UserApi\RoverManager.cs`, `Rover\RoverProject\Rover.cs`, and the requirement-specific files below.
- **Helped most with:** Breaking down the requirements and relating each one to focused checks.

## Requirement 1: calibration and pose estimation
- **Tool:** GitHub Copilot.
- **Asked:** Store calibration per rover and estimate its position and heading from left/right motor power and elapsed time. Should the solution be rebuilt and RoverConsole used to test it?
- **Got:** `RoverCalibration`, `RoverPose`, and a differential-drive estimator were added. `Rover` tracks elapsed command time, bounded by the existing 750 ms dead-man timeout. The status endpoint exposes `estimatedPose`. RoverConsole connects directly and does not load the API's per-rover settings, so the suggested test was simulator + UserApi + API drive requests.
- **Changed:** Copilot added straight-line and circular-turn pose integration, configuration validation, and status reporting. The API build succeeded; a package advisory and an unrelated unused-field warning were reported.
- **Files:** `Rover\RoverProject\PoseEstimation.cs`, `Rover\RoverProject\Rover.cs`, `API\UserApi\RoverManager.cs`, `API\UserApi\Program.cs`, `API\UserApi\appsettings.json`.
- **Helped most with:** Connecting motor commands, elapsed time, calibration, and the API status response.

## Requirement 1: null pose and configuration
- **Tool:** GitHub Copilot.
- **Asked:** Why is `estimatedPose` null? Where should calibration values be entered? Why was it still null after editing settings?
- **Got:** Null means calibration is not configured for that rover. Enter positive left speed, right speed, and track width under that rover's `Calibration` section in `appsettings.json`, not in `PoseEstimation.cs`. Restart UserApi because settings are read at startup. The example numbers shown during the discussion were format examples, not real measurements.
- **Changed:** The user supplied test configuration and observed the status values changing. Copilot explained how to locate and verify the settings.
- **Files:** `API\UserApi\appsettings.json`, `API\UserApi\RoverManager.cs`, `Rover\RoverProject\PoseEstimation.cs`.
- **Helped most with:** Diagnosing a null estimate and distinguishing example values from measured calibration.

## Requirement 2: the home point and saved trail
- **Tool:** GitHub Copilot.
- **Asked:** After the pose values changed, could work move to Requirement 2? Is the simulator's starting location home, and where is the trail saved?
- **Got:** Home is the estimator's relative `(0, 0, 0)` starting reference when the API starts, not the simulator's world coordinates. Timestamped estimated poses are appended one JSON object per line to `pose-trail.jsonl`; it is not a JSON array and does not record every simulator physics tick.
- **Changed:** Copilot added the home marker and pose-trail logging. The user checked the resulting file. Each API start records a new home marker.
- **Files:** `API\UserApi\Api\PoseTrailLog.cs`, `API\UserApi\RoverManager.cs`, `API\UserApi\Program.cs`, `Rover\RoverProject\Rover.cs`; runtime output: `API\UserApi\Data\pose-trail.jsonl`.
- **Helped most with:** Explaining relative coordinates and where to find the persisted trail.

## Requirement 3: watchdog and returning along the trail
- **Tool:** GitHub Copilot.
- **Asked:** Start a return after the driver has been quiet longer than the configured setting. How should that be tested in the simulator, and is leaving the simulator idle enough?
- **Got:** First create a trail away from home using API drive commands. The dead-man timeout stops unrefreshed movement after 750 ms; the configured simulator watchdog begins a return after five seconds of quiet. The return follows saved trail points backward. Idle time alone is insufficient if there is no trail to return along.
- **Changed:** Copilot added watchdog settings and return logic. Initial implementation was built, with the live return still needing testing at that point.
- **Files:** `API\UserApi\RoverManager.cs`, `API\UserApi\appsettings.json`, `API\UserApi\Data\pose-trail.jsonl`.
- **Helped most with:** Separating the short motor timeout from the longer return timer.

## Simulator controls, calibration, and inaccurate returns
- **Tool:** GitHub Copilot.
- **Asked:** Why did moving the simulator with arrow keys fail to add trail points? Why did the rover return strangely? After an interruption to the work, could Copilot continue?
- **Got:** Simulator arrow keys move the simulator directly and bypass the API's pose, trail, and watchdog. API drive requests or an API-connected client must be used. The initial example calibration did not match simulator physics. The API must be restarted after settings change; a running API can also lock the normal build output.
- **Changed:** Copilot set the **simulator-only** calibration to 40 cm/s for each side at full power and a track width of approximately 25.4648 cm, derived from the simulator model. An isolated build succeeded; the user later reported that the return appeared to work.
- **Files:** `API\UserApi\appsettings.json`, `Rover\GalaxyRVR.Simulator\RoverSimulation.cs`, `Rover\RoverProject\PoseEstimation.cs`.
- **Helped most with:** Diagnosing the difference between simulator movement and API-estimated movement.

## Saving progress with Git
- **Tool:** GitHub Copilot.
- **Asked:** Can the progress or an individual requirement be committed to GitHub?
- **Got:** A commit records changes locally; a push sends commits to GitHub. Review changed files before staging, especially request examples or settings that could contain credentials. Suggested commit messages described the corresponding requirement.
- **Changed:** Copilot did not commit or push on those occasions; the user later made requirement commits.
- **Files:** `API\UserApi\UserApi.http`, `API\UserApi\appsettings.json`, and the relevant changed requirement files.
- **Helped most with:** Explaining checkpoints and warning against committing passwords or tokens.

## Requirement 4: shortcut or retrace
- **Tool:** GitHub Copilot.
- **Asked:** Make the return take a shorter route if clear and retrace when it is not; include comments naming the requirement. Should it be tested on a real rover or left for later?
- **Got:** The implementation attempts a direct route only when it is shorter and sensor readings suggest it is clear; otherwise it attempts to retrace and stops if the route cannot be verified. The direct shortcut passed an isolated simulator check. Blocked scenarios stopped, but a complete blocked-path retrace was not verified. Front sensors cannot establish that the full width of a route is clear.
- **Changed:** Copilot added a simulator-first, opt-in approximation and Requirement 4 comments. The user chose to proceed to Requirement 5 while leaving this requirement in progress.
- **Files:** `API\UserApi\RoverManager.cs`, `API\UserApi\appsettings.json`.
- **Helped most with:** Identifying the safety limitation and distinguishing a clear-path test from complete obstacle handling.

## Requirement 5: sensors and user stop
- **Tool:** GitHub Copilot.
- **Asked:** Make ultrasonic and IR sensors stop a return; allow any user to cancel it. How can this be tested, why did a stopped rover not return, and do the sensors mean it can be stuck?
- **Got:** During an automatic return, ultrasonic distance under 15 cm or either IR sensor stops and cancels the return. Any authenticated user can call stop. A cancelled active return does not restart until a new drive command re-arms it. The implementation does not plan a way around an obstacle; a person must move the rover. The observed close-wall/IR condition explained one stopped return.
- **Changed:** Copilot added sensor and stop handling. Isolated simulator checks covered ultrasonic, each IR sensor, and a different user's stop. These rules apply to automatic return, not as a general manual-driving obstacle guard.
- **Files:** `API\UserApi\RoverManager.cs`, `API\UserApi\Program.cs`.
- **Helped most with:** Explaining the safety stop, cancellation, and why the rover may remain stopped.

## Requirement 6: driver and administrator takeover
- **Tool:** GitHub Copilot.
- **Asked:** Let the original driver or an admin take control during return; reject anyone else with 409. How should the behavior be tested with users A and B?
- **Got:** During an active return, the last accepted driver or an admin can issue a drive request; a different user receives HTTP 409. The drive endpoint still requires `rover.drive`. Test by signing in as two users, driving as A, waiting for the return, trying B's request, then taking over as A. The 409 rule applies while return is active.
- **Changed:** Copilot added identity/role checks and HTTP conflict handling; isolated simulator and HTTP checks passed. The user reported the test worked.
- **Files:** `API\UserApi\RoverManager.cs`, `API\UserApi\Program.cs`, `API\UserApi\UserApi.http`.
- **Helped most with:** The ownership rule and an observable two-user test.

## Requirement 6: signing in as another user
- **Tool:** GitHub Copilot.
- **Asked:** How can user A and user B use separate tokens? Why did an error appear when trying user B?
- **Got:** Each request carries its own token. Use separate login requests, then reference the correct login's `access_token` in each drive request. The reported `invalid_grant` came from the second user's login because the credentials did not match, not from the return conflict rule. Create the second account if necessary, then sign in again.
- **Changed:** Copilot explained a separate request block and credential troubleshooting; the user later reported success. Secrets and example credentials are intentionally omitted from this log.
- **Files:** `API\UserApi\UserApi.http`, `API\UserApi\OAuth\TokenEndpoints.cs`.
- **Helped most with:** Separating authentication failure from HTTP 409 ownership behavior.

## Requirement 6: administrator control while another user drives
- **Tool:** GitHub Copilot.
- **Asked:** If user B is driving, can an admin take control, and how should that be tested?
- **Got:** During an automatic return, an admin with `rover.drive` can take control. While B is actively driving, the existing short manual-control window still applies: an admin does not immediately override it through the drive endpoint. Any authenticated user may stop, or the admin may wait for the control window to expire. For the takeover test, sign in both users first, start a return from B's trail, then send the admin drive request while return is active.
- **Changed:** No separate change was claimed for ordinary manual-driving priority; the answer clarified the existing behavior.
- **Files:** `API\UserApi\RoverManager.cs`, `API\UserApi\Program.cs`.
- **Helped most with:** Distinguishing a return takeover from ordinary active driving.

## Requirement 7: return history
- **Tool:** GitHub Copilot.
- **Asked:** Can each return and its outcome be stored in JSON? Will a history file appear in Data when the simulator returns?
- **Got:** `return-history.jsonl` stores a `started` entry and a `finished` entry linked by `returnId`. Outcomes include completed, taken over, stopped, obstacle, path unavailable, failed, and interrupted. An unfinished start is recorded as interrupted during API startup recovery. The file appears when the first automatic return starts; a stop during return cancels it rather than starting it.
- **Changed:** Copilot added history persistence and return-attempt tracking. The start must be written before automatic movement; errors are logged. Isolated checks covered outcomes, interrupted recovery, and a start-write failure.
- **Files:** `API\UserApi\Api\ReturnHistoryLog.cs`, `API\UserApi\RoverManager.cs`, `API\UserApi\Program.cs`; runtime output: `API\UserApi\Data\return-history.jsonl`.
- **Helped most with:** Covering all return outcomes, not just successful arrivals.

## Requirement 8: pose maths tests and project-wide quality
- **Tool:** GitHub Copilot.
- **Asked:** Add unit tests for pose maths and trail simplification. Are these related to Requirements 1 and 2, and how do they relate to the overview's Swagger scopes, driver-lock, dead-man, ticket-expiry, parsing, and README/architecture requirements?
- **Got:** Pose maths comes from Requirement 1 and the trail from Requirement 2, but saving a trail is not the same as simplifying it. Seven pose cases covered forward/reverse motion, per-side calibration, turns, heading, and no movement. The overview's quality items are additional project-wide work and were not claimed as completed merely because Route 2 tests exist.
- **Changed:** Copilot added an xUnit project and connected it to the FinalProject solution. Tests can be run with Visual Studio Test Explorer.
- **Files:** `Rover\RoverProject.Tests\PoseEstimatorTests.cs`, `Rover\RoverProject.Tests\RoverProject.Tests.csproj`, `Rover\RoverProject\RoverProject.csproj`, `FinalProject\FinalProject.slnx`.
- **Helped most with:** Creating rover-independent pose checks and separating route-specific tests from project-wide quality requirements.

## Requirement 8: trail simplification and clarification
- **Tool:** GitHub Copilot.
- **Asked:** How will trail simplification be tested if it does not exist? Was Copilot asking for an opinion or waiting for approval, and had the work actually been done?
- **Got:** Copilot first explained a proposed helper and tests but had not implemented them yet; after the user pointed out the ambiguity, it apologized and did the work. The helper conservatively removes intermediate points on exactly straight sections while preserving endpoints, turns, reversals, and heading changes. Empty and short trails are also tested.
- **Changed:** Copilot added `TrailSimplifier` and its tests; the 13 pose/trail cases passed. **The return implementation does not use this helper**, so this did not change rover movement or establish safe simplified returns.
- **Files:** `Rover\RoverProject\TrailSimplifier.cs`, `Rover\RoverProject.Tests\TrailSimplifierTests.cs`.
- **Helped most with:** Providing a testable helper and correcting an unclear handoff about whether work was complete.

## Choosing an extension
- **Tool:** GitHub Copilot.
- **Asked:** Are all requirements done, and which route extension is easiest and fastest? The brief requires the feature to go through the API and be proposed in the README before implementation; it describes different possible marks for an exact idea versus adaptations.
- **Got:** Saving progress was reasonable, but Requirement 4's blocked retrace was still unverified and the simplifier was not integrated into returns. Copilot recommended a notification feed with read/unread tracking because return events already existed; grading remains the instructor's decision. A real rover still needs measured calibration and careful testing.
- **Changed:** The user selected the feed. Its proposal was written in `README.md` before feature implementation.
- **Files:** `README.md`, `API\UserApi\Api\ReturnHistoryLog.cs`.
- **Helped most with:** Selecting a small extension that builds on existing work without adding new movement.

## Extension: return notification feed
- **Tool:** GitHub Copilot.
- **Asked:** Build the notification feed with read/unread tracking.
- **Got:** `GET /api/notifications` lets the authenticated original driver list their return starts and outcomes, with an `unreadOnly` filter. `POST /api/notifications/{returnId}/{eventName}/read` marks an owned event read; repeated requests are safe. Both require `rover.read`. The client polls; this is not push messaging.
- **Changed:** Copilot added persistent read receipts, user-specific filtering, endpoint descriptions, and tests. Existing return-history events are initially unread. Unit tests and isolated authenticated HTTP checks covered ownership, filtering, repeated reads, and persistence across restart.
- **Files:** `README.md`, `API\UserApi\Api\ReturnNotificationFeed.cs`, `API\UserApi\Api\ReturnHistoryLog.cs`, `API\UserApi\Program.cs`, `API\UserApi.Tests\ReturnNotificationFeedTests.cs`; runtime receipts: `API\UserApi\Data\notification-reads.jsonl`.
- **Helped most with:** Reusing persisted return events while adding separate per-driver read status.

## Extension: using and troubleshooting notifications
- **Tool:** GitHub Copilot.
- **Asked:** How do I use the feed? Why did Swagger return 401? Does a 200 response mean it works, and is this an extension?
- **Got:** The screenshot showed `invalid_token`. Obtain a fresh **access token**, not the refresh token, for the user who drove; authorize Swagger and call GET. A 200 response showed unread `started` and `finished` events with a completed outcome. To mark one read, supply its `returnId` and event name to POST; 204 indicates success, and a subsequent unread-only GET should omit that event. The screenshot did not show the POST response code, so that success was not independently confirmed there.
- **Changed:** The user exercised the existing endpoints; Copilot explained the authentication and response fields. Tokens are omitted from this log.
- **Files:** `API\UserApi\Program.cs`, `API\UserApi\Api\ReturnNotificationFeed.cs`, `API\UserApi\UserApi.http`.
- **Helped most with:** Diagnosing authentication and interpreting the Swagger results.

## Choosing a second extension
- **Tool:** GitHub Copilot.
- **Asked:** Add one or two more ideas; is a Sentry Patrol feature easy, or is another route idea quicker?
- **Got:** Patrol would need route definition, automatic movement, interruption handling, and safe return behavior. Copilot recommended breadcrumb snapshots instead because the project already had a shared camera reader and snapshot support. The feature still required distance tracking, storage, API access, and testing.
- **Changed:** The user chose breadcrumbs. Copilot proposed them in the README before implementing them.
- **Files:** `README.md`, `Rover\RoverProject\Camera.cs`, `API\UserApi\CameraStreamHub.cs`.
- **Helped most with:** Comparing the scope of patrol automation with reuse of existing camera code.

## Extension: breadcrumb camera snapshots
- **Tool:** GitHub Copilot.
- **Asked:** Save a picture approximately every metre of outbound travel so a user can review the way home, and make the feature available through the API.
- **Got:** The API tracks estimated distance between outbound pose samples. At an estimated metre boundary it queues a recent camera frame for background storage with its rover, pose, distance, and timestamp. Return movement is not counted. The list and image endpoints require `rover.read`; missing or stale frames and storage errors are reported rather than presented as successful captures.
- **Changed:** Copilot added the distance tracker, bounded background image store, camera-frame timestamp, API endpoints, README instructions, and tests. An isolated simulator run captured a JPEG, retrieved it over an authenticated endpoint, and checked that it remained available after API restart. The implementation uses estimated rather than physical measured distance, so the capture position is approximate.
- **Files:** `README.md`, `API\UserApi\Api\BreadcrumbDistanceTracker.cs`, `API\UserApi\Api\BreadcrumbStore.cs`, `API\UserApi\RoverManager.cs`, `API\UserApi\Program.cs`, `Rover\RoverProject\Camera.cs`, `API\UserApi.Tests\BreadcrumbTests.cs`; runtime images and metadata: `API\UserApi\Data\breadcrumbs`.
- **Helped most with:** Connecting the existing camera to estimated travel without doing file writes on the driving thread.

## Extension: finding an image ID and testing breadcrumbs
- **Tool:** GitHub Copilot.
- **Asked:** Which value is the image ID? Why did the list remain empty after moving around? Was the camera off, and should MAUI be used?
- **Got:** `breadcrumbs: []` means no image exists yet; once a capture is listed, use its `id` as `breadcrumbId` in the image endpoint. `cameraRunning: true` means the API camera reader is running, but it does not by itself prove a frame was saved. `missedCount` and `lastError` report missed captures during the current API run. Simulator arrow keys bypass the API pose estimator.
- **Changed:** Copilot inspected timestamped drive, return, and pose logs without changing them. Recent outbound trips were approximately 70 cm and 66 cm before completed returns reset the counter; some commands turned in place. Copilot clarified that a single unrefreshed drive command lasts at most 750 ms and that MAUI continuously renews joystick commands. The user then reported the feature working.
- **Files:** `API\UserApi\Program.cs`, `API\UserApi\Api\BreadcrumbDistanceTracker.cs`, `API\UserApi\Api\BreadcrumbStore.cs`, `Rover\RoverApp\RoverApp\Components\Pages\Home.razor`; runtime logs under `API\UserApi\Data`.
- **Helped most with:** Using the actual recorded distance and control timing instead of assuming the camera was the problem.

## Remaining verification and known limitations
- **Tool:** GitHub Copilot.
- **Asked:** Can the project be wrapped up and then tested on the real rover?
- **Got:** Simulator checks and reported user observations do not prove physical-rover behavior. Requirement 4's complete blocked-path retrace remains unverified, its shortcut detection is a simulator-first approximation, and the tested trail simplifier is not used by returns. Physical calibration has not been measured in this conversation. The overview's broader quality requirements also need their own review. A build reported an existing high-severity advisory for `Microsoft.Bcl.Cryptography` 10.0.2.
- **Changed:** No real-rover calibration or physical test was claimed. Breadcrumb and notification functionality were exercised in simulator/API checks; the user reported the breadcrumb test working.
- **Files:** `API\UserApi\RoverManager.cs`, `API\UserApi\appsettings.json`, `Rover\RoverProject\TrailSimplifier.cs`, `README.md`.
- **Helped most with:** Recording what is still uncertain rather than treating a commit or simulator result as complete validation.

## Preparing the AI assistance log
- **Tool:** GitHub Copilot.
- **Asked:** Summarize the project questions and answers in an `AI-LOG.md` using Tool, Asked, Got, Changed, Files, and Helped most with fields, and publish it to GitHub if possible.
- **Got:** A topic-by-topic summary of the conversation available in this session, including tests, user observations, troubleshooting, and outstanding limitations. Questions and answers are paraphrased rather than represented as a complete verbatim transcript.
- **Changed:** Copilot prepared this log from the available conversation and repository history, without including tokens, passwords, or private test data.
- **Files:** `AI-LOG.md`.
- **Helped most with:** Organizing the project conversation into a reviewable AI-use record.

## Reflection
1. Where did AI help the most? Name the three entries that saved you the most time, and why.  
   I think having permission to use AI in this project is a huge advantage, because it could think faster and find the piece of error or piece that needs to change faster than my brain. With something completely new like this project, I'll be honest that I felt lost in the last couple of weeks during the API and Rover lab, so when I got this project, I didn't even know what to do, and with a very limited amount of time I didn't even know if I could finish it or not. With AI help, it's very impressive that it can plan the program very fast and tell me what to do, what to implement to modify my own program and fix my errors. I'm not sure which entries saved me the most time because the project itself is already a huge one.
    
2. Where did it get something wrong, and how did you find out?  
 There were a few moments after I did exactly what Copilot told me; my program crashed because it missed some information; it was a package that had not been installed, a wrong file path, etc., and sometimes Copilot misunderstood and gave me a wrong instruction. Sometimes, it enhanced my code without my permission and made it really difficult to read and understand, so I had to specifically tell it that, "Do not improve my code, follow this structure" kinda things.
  
3. What would you not hand to an AI tool next time, and why?  
   Well, if I have more time to digest and understand this API structure and Rover lab, I'll probably be better prepared and can manage to do it on my own without AI help. However, as I said, with a very limited amount of time and so many projects that need to be done, AI is still a good tool to speed up the progress. But I don't trust AI 100%, because sometimes if it misunderstands your prompt, it might give you a wrong answer, so I'll always check what it gives me first before I put it into my project.
   
4. One thing you understand now because you had to fix or question an AI answer.  
   Probably the entire project, such as how I can use the UserApi.http and Swagger UI to test things. 
