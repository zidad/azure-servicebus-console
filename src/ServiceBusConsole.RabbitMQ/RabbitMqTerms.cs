namespace ServiceBusConsole.RabbitMQ;

/// <summary>RabbitMQ's words: a server lists its virtual hosts.</summary>
public static class RabbitMqTerms
{
    public static BrokerTerms Terms { get; } = new(
        new(Strings.RabbitMqTerms_Server, Strings.RabbitMqTerms_Servers, Strings.RabbitMqTerms_ServerInText, Strings.RabbitMqTerms_ServersInText,
            "🐰", "server", 's', Strings.RabbitMqTerms_ServerOption, Strings.RabbitMqTerms_ServerScriptOption),
        new(Strings.RabbitMqTerms_VirtualHost, Strings.RabbitMqTerms_VirtualHosts, Strings.RabbitMqTerms_VirtualHostInText,
            Strings.RabbitMqTerms_VirtualHostsInText, "🏠", "vhost", 'v', Strings.RabbitMqTerms_VirtualHostOption, Strings.RabbitMqTerms_VirtualHostScriptOption),
        Strings.RabbitMqTerms_SignInHint,
        Strings.RabbitMqTerms_NoDefaultServer);
}
