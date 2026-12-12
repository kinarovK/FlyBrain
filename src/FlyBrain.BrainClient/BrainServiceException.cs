using System.Net;
using System.Text.Json;

namespace FlyBrain.BrainClient;

/// <summary>
/// An error answered by the brain service (<c>{"error": {"code", "message", "details"}}</c>). Every stable code has
/// its own subclass (see <see cref="Create"/>), so callers can catch the case they handle; <see cref="Code"/> stays
/// the contract. Unknown codes (newer services) arrive as this base type.
/// </summary>
public class BrainServiceException : Exception
{
    public BrainServiceException(HttpStatusCode statusCode, BrainServiceError error)
        : base(error.Message)
    {
        StatusCode = statusCode;
        Code = error.Code;
        Details = error.Details;
    }

    public HttpStatusCode StatusCode { get; }

    public string Code { get; }

    public JsonElement? Details { get; }

    /// <summary>The typed exception for <paramref name="error"/>'s code (base type for unknown codes).</summary>
    public static BrainServiceException Create(HttpStatusCode statusCode, BrainServiceError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error.Code switch
        {
            BrainServiceErrorCodes.GraphNotReady => new GraphNotReadyException(statusCode, error),
            BrainServiceErrorCodes.LayoutNotReady => new LayoutNotReadyException(statusCode, error),
            BrainServiceErrorCodes.SessionNotFound => new SessionNotFoundException(statusCode, error),
            BrainServiceErrorCodes.UnknownRootId => new UnknownRootIdException(statusCode, error),
            BrainServiceErrorCodes.SessionBusy => new SessionBusyException(statusCode, error),
            BrainServiceErrorCodes.InvalidConfiguration => new InvalidConfigurationException(statusCode, error),
            BrainServiceErrorCodes.UnsupportedMode => new UnsupportedModeException(statusCode, error),
            BrainServiceErrorCodes.InvalidStepCount => new InvalidStepCountException(statusCode, error),
            BrainServiceErrorCodes.RecordingLimitExceeded => new RecordingLimitExceededException(statusCode, error),
            BrainServiceErrorCodes.ResourceLimitExceeded => new ResourceLimitExceededException(statusCode, error),
            BrainServiceErrorCodes.NumericalFailure => new NumericalFailureException(statusCode, error),
            BrainServiceErrorCodes.RunawayActivity => new RunawayActivityException(statusCode, error),
            BrainServiceErrorCodes.CalibrationNotReady => new CalibrationNotReadyException(statusCode, error),
            BrainServiceErrorCodes.CalibrationMismatch => new CalibrationMismatchException(statusCode, error),
            BrainServiceErrorCodes.PlasticityUnsupportedMode => new PlasticityUnsupportedModeException(statusCode, error),
            BrainServiceErrorCodes.PlasticityNotEnabled => new PlasticityNotEnabledException(statusCode, error),
            BrainServiceErrorCodes.InvalidReward => new InvalidRewardException(statusCode, error),
            BrainServiceErrorCodes.UnknownCompartment => new UnknownCompartmentException(statusCode, error),
            BrainServiceErrorCodes.WeightsFingerprintMismatch => new WeightsFingerprintMismatchException(statusCode, error),
            BrainServiceErrorCodes.WeightsChecksumMismatch => new WeightsChecksumMismatchException(statusCode, error),
            BrainServiceErrorCodes.WeightsOutOfBounds => new WeightsOutOfBoundsException(statusCode, error),
            BrainServiceErrorCodes.WeightsInvalid => new WeightsInvalidException(statusCode, error),
            BrainServiceErrorCodes.InternalError => new BrainInternalErrorException(statusCode, error),
            _ => new BrainServiceException(statusCode, error),
        };
    }
}

/// <summary>The stable error codes of Brain Service API v1 (docs/brain-service-integration.md, "Error contract").</summary>
public static class BrainServiceErrorCodes
{
    public const string GraphNotReady = "GRAPH_NOT_READY";
    public const string LayoutNotReady = "LAYOUT_NOT_READY";
    public const string SessionNotFound = "SESSION_NOT_FOUND";
    public const string UnknownRootId = "UNKNOWN_ROOT_ID";
    public const string SessionBusy = "SESSION_BUSY";
    public const string InvalidConfiguration = "INVALID_CONFIGURATION";
    public const string UnsupportedMode = "UNSUPPORTED_MODE";
    public const string InvalidStepCount = "INVALID_STEP_COUNT";
    public const string RecordingLimitExceeded = "RECORDING_LIMIT_EXCEEDED";
    public const string ResourceLimitExceeded = "RESOURCE_LIMIT_EXCEEDED";
    public const string NumericalFailure = "NUMERICAL_FAILURE";
    public const string RunawayActivity = "RUNAWAY_ACTIVITY";
    public const string CalibrationNotReady = "CALIBRATION_NOT_READY";
    public const string CalibrationMismatch = "CALIBRATION_MISMATCH";
    public const string PlasticityUnsupportedMode = "PLASTICITY_UNSUPPORTED_MODE";
    public const string PlasticityNotEnabled = "PLASTICITY_NOT_ENABLED";
    public const string InvalidReward = "INVALID_REWARD";
    public const string UnknownCompartment = "UNKNOWN_COMPARTMENT";
    public const string WeightsFingerprintMismatch = "WEIGHTS_FINGERPRINT_MISMATCH";
    public const string WeightsChecksumMismatch = "WEIGHTS_CHECKSUM_MISMATCH";
    public const string WeightsOutOfBounds = "WEIGHTS_OUT_OF_BOUNDS";
    public const string WeightsInvalid = "WEIGHTS_INVALID";
    public const string InternalError = "INTERNAL_ERROR";

    public static IReadOnlyList<string> All { get; } =
    [
        GraphNotReady, LayoutNotReady, SessionNotFound, UnknownRootId, SessionBusy, InvalidConfiguration, UnsupportedMode, InvalidStepCount,
        RecordingLimitExceeded, ResourceLimitExceeded, NumericalFailure, RunawayActivity, CalibrationNotReady, CalibrationMismatch,
        PlasticityUnsupportedMode, PlasticityNotEnabled, InvalidReward, UnknownCompartment, WeightsFingerprintMismatch, WeightsChecksumMismatch,
        WeightsOutOfBounds, WeightsInvalid, InternalError,
    ];
}

public sealed class GraphNotReadyException(HttpStatusCode statusCode, BrainServiceError error) : BrainServiceException(statusCode, error);

public sealed class LayoutNotReadyException(HttpStatusCode statusCode, BrainServiceError error) : BrainServiceException(statusCode, error);

public sealed class SessionNotFoundException(HttpStatusCode statusCode, BrainServiceError error) : BrainServiceException(statusCode, error);

public sealed class UnknownRootIdException(HttpStatusCode statusCode, BrainServiceError error) : BrainServiceException(statusCode, error);

public sealed class SessionBusyException(HttpStatusCode statusCode, BrainServiceError error) : BrainServiceException(statusCode, error);

public sealed class InvalidConfigurationException(HttpStatusCode statusCode, BrainServiceError error) : BrainServiceException(statusCode, error);

public sealed class UnsupportedModeException(HttpStatusCode statusCode, BrainServiceError error) : BrainServiceException(statusCode, error);

public sealed class InvalidStepCountException(HttpStatusCode statusCode, BrainServiceError error) : BrainServiceException(statusCode, error);

public sealed class RecordingLimitExceededException(HttpStatusCode statusCode, BrainServiceError error) : BrainServiceException(statusCode, error);

public sealed class ResourceLimitExceededException(HttpStatusCode statusCode, BrainServiceError error) : BrainServiceException(statusCode, error);

public sealed class NumericalFailureException(HttpStatusCode statusCode, BrainServiceError error) : BrainServiceException(statusCode, error);

public sealed class RunawayActivityException(HttpStatusCode statusCode, BrainServiceError error) : BrainServiceException(statusCode, error);

/// <summary>No calibration artifact (503 CALIBRATION_NOT_READY).</summary>
public sealed class CalibrationNotReadyException(HttpStatusCode statusCode, BrainServiceError error) : BrainServiceException(statusCode, error);

/// <summary>The calibration artifact belongs to another domain (409 CALIBRATION_MISMATCH).</summary>
public sealed class CalibrationMismatchException(HttpStatusCode statusCode, BrainServiceError error) : BrainServiceException(statusCode, error);

/// <summary>Plasticity requested outside mushroom_body (422 PLASTICITY_UNSUPPORTED_MODE).</summary>
public sealed class PlasticityUnsupportedModeException(HttpStatusCode statusCode, BrainServiceError error) : BrainServiceException(statusCode, error);

/// <summary>Reward, weights or reset_weights on a session created without plasticity (409 PLASTICITY_NOT_ENABLED).</summary>
public sealed class PlasticityNotEnabledException(HttpStatusCode statusCode, BrainServiceError error) : BrainServiceException(statusCode, error);

/// <summary>Reward outside [-1, 1], non-finite, or explicit dopamine outside [0, 1] (422 INVALID_REWARD).</summary>
public sealed class InvalidRewardException(HttpStatusCode statusCode, BrainServiceError error) : BrainServiceException(statusCode, error);

public sealed class UnknownCompartmentException(HttpStatusCode statusCode, BrainServiceError error) : BrainServiceException(statusCode, error);

/// <summary>An imported weight file belongs to another domain, calibration, rule or parameters (409 WEIGHTS_FINGERPRINT_MISMATCH).</summary>
public sealed class WeightsFingerprintMismatchException(HttpStatusCode statusCode, BrainServiceError error) : BrainServiceException(statusCode, error)
{
    /// <summary>The identity fields that differ (from <c>details.fields</c>).</summary>
    public IReadOnlyList<string> Fields { get; } =
        error.Details is { ValueKind: JsonValueKind.Object } details && details.TryGetProperty("fields", out var fields) && fields.ValueKind == JsonValueKind.Array
            ? fields.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!).ToArray()
            : [];
}

public sealed class WeightsChecksumMismatchException(HttpStatusCode statusCode, BrainServiceError error) : BrainServiceException(statusCode, error);

public sealed class WeightsOutOfBoundsException(HttpStatusCode statusCode, BrainServiceError error) : BrainServiceException(statusCode, error);

public sealed class WeightsInvalidException(HttpStatusCode statusCode, BrainServiceError error) : BrainServiceException(statusCode, error);

public sealed class BrainInternalErrorException(HttpStatusCode statusCode, BrainServiceError error) : BrainServiceException(statusCode, error);
