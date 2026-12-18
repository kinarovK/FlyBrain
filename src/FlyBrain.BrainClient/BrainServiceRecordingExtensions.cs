namespace FlyBrain.BrainClient;

public static class BrainServiceRecordingExtensions
{
    /// <summary>
    /// Steps the session with the given recording and returns the result together with its
    /// (non-null) recording. The neural result is identical to the same step without recording.
    /// </summary>
    public static async Task<(BrainStepResult Result, BrainStepRecording Recording)> StepWithRecordingAsync(
        this IBrainServiceClient client,
        string sessionId,
        BrainStepRequest request,
        BrainRecordRequest record,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(record);
        var recordedRequest = new BrainStepRequest
        {
            Steps = request.Steps,
            Stimulus = request.Stimulus,
            MaxReturnedEvents = request.MaxReturnedEvents,
            Record = record,
        };
        var result = await client.StepAsync(sessionId, recordedRequest, cancellationToken);
        var recording = result.Recording
            ?? throw new InvalidOperationException("The brain service did not return the requested recording.");
        return (result, recording);
    }
}
