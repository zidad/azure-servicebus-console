using System.Net;
using EasyNetQ.Management.Client;
using RabbitMQ.Client.Exceptions;

namespace ServiceBusConsole.RabbitMQ;

/// <summary>One line for what the user can fix: the server can't be reached, refuses the user, or has no such queue.</summary>
internal static class RabbitMqErrors
{
    // AMQP's access-refused: the user has no permissions on the virtual host.
    private const int NotAllowed = 530;

    public static async Task<T> Management<T>(RabbitMqOptions options, Func<Task<T>> call)
    {
        try
        {
            return await call();
        }
        catch (UnexpectedHttpStatusCodeException e) when (e.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw new InvalidOperationException(Strings.FormatRabbitMqErrors_Refused(options.Management.Authority, options.User), e);
        }
        catch (Exception e) when (Chain(e).Any(c => c is HttpRequestException))
        {
            throw new InvalidOperationException(Strings.FormatRabbitMqErrors_ManagementUnreachable(options.Management.Authority), e);
        }
    }

    /// <summary>Why the AMQP connection did not open.</summary>
    public static Exception Amqp(RabbitMqOptions options, string vhost, Exception e) => Chain(e) switch
    {
        var chain when chain.Any(c => c is AuthenticationFailureException) =>
            new InvalidOperationException(Strings.FormatRabbitMqErrors_Refused(options.Amqp.Authority, options.User), e),
        var chain when chain.Any(IsNotAllowed) =>
            new InvalidOperationException(Strings.FormatRabbitMqErrors_NoVhostAccess(options.User, vhost), e),
        _ => new InvalidOperationException(Strings.FormatRabbitMqErrors_AmqpUnreachable(options.Amqp.Authority), e),
    };

    public static bool IsNotAllowed(Exception e) => e is OperationInterruptedException { ShutdownReason.ReplyCode: NotAllowed };

    public static bool IsNotFound(Exception e) => e is UnexpectedHttpStatusCodeException { StatusCode: HttpStatusCode.NotFound };

    /// <summary>AMQP's 404, from a passive declare of something that isn't there.</summary>
    public static bool IsAmqpNotFound(Exception e) => e is OperationInterruptedException { ShutdownReason.ReplyCode: 404 };

    private static IEnumerable<Exception> Chain(Exception e) => e switch
    {
        AggregateException aggregate => [e, .. aggregate.InnerExceptions.SelectMany(Chain)],
        { InnerException: { } inner } => [e, .. Chain(inner)],
        _ => [e],
    };
}
