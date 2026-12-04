# PROG225 Rover Starter

The starting point for the GalaxyRVR labs. Open `RoverLab.slnx` in Visual Studio and start Lab R1.

```
RoverLab.slnx
  RoverProject/          class library: you build the rover classes here
    Provided/
      WebSocketLink.cs   given to you: sends and receives WebSocket messages (do not change)
  RoverConsole/          console app that tests your library (already references RoverProject)
  GalaxyRVR.Simulator/   a fake rover that runs on your workstation
```

## Run the simulator

```powershell
dotnet run --project GalaxyRVR.Simulator -- --name Rover99
```

In Visual Studio: right-click **GalaxyRVR.Simulator**, then **Debug > Start New Instance**.

- Control: `ws://localhost:8765`
- Video: `http://localhost:9000/mjpg` (open it in a browser)
- Arrow keys in the simulator window move the rover by hand. `--help` lists the options.

The simulator speaks exactly the same protocol as a real rover and follows the same firmware rules,
so the same code works on both. Only the address changes: `localhost` or `192.168.4.1`.

The simulator is Windows-only (it draws the video with System.Drawing).
