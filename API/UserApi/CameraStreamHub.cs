using RoverProject;

namespace UserApi
{
    public sealed class CameraStreamHub
    {
        private readonly object _startLock = new();

        // Start the shared camera reader once; all viewers subscribe to its frames.
        public void EnsureStarted(Camera camera)
        {
            lock (_startLock)
            {
                if (!camera.IsRunning)
                    camera.Start();
            }
        }
    }
}
