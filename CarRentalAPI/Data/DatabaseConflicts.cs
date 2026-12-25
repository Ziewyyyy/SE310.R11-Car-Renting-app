using Npgsql;

namespace CarRentalAPI.Data;

internal static class DatabaseConflicts
{
    internal static bool IsSerializationFailure(Exception ex) =>
        ex is PostgresException { SqlState: PostgresErrorCodes.SerializationFailure } ||
        ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.SerializationFailure };
}
