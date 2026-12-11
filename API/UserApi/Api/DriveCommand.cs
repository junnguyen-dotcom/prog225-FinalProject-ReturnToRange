namespace UserApi.Api
{
    // JSON body accepted by the drive endpoint; each value must be between -100 and 100.
    public sealed record DriveCommand(int Left, int Right);

}
