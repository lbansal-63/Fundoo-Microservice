using Fundoo.Notification.Application.Abstractions;
using Fundoo.Notification.Application.Emails;
using Fundoo.Notification.Infrastructure.Email;
using Fundoo.Notification.Infrastructure.Messaging;
using Fundoo.Notification.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Fundoo.Notification.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddNotificationInfrastructure(this IServiceCollection services, IConfiguration config)
    {
        var connectionString = config.GetConnectionString("NotificationDb")
            ?? config.GetConnectionString("UserDb")
            ?? "Host=localhost;Port=5432;Database=fundoonotes_notification;Username=postgres;Password=postgres";

        services.AddDbContext<NotificationDbContext>(o =>
            o.UseNpgsql(connectionString, npgsql =>
                npgsql.MigrationsAssembly(typeof(NotificationDbContext).Assembly.FullName)));

        services.AddOptions<SmtpOptions>()
            .Bind(config.GetSection("Smtp"))
            .Validate(o => !string.IsNullOrWhiteSpace(o.Host) && !string.IsNullOrWhiteSpace(o.FromAddress),
                      "Smtp:Host and Smtp:FromAddress are required.")
            .ValidateOnStart();

        services.Configure<GmailOptions>(config.GetSection("Gmail"));
        services.AddScoped<IEmailSender, GmailEmailSender>();
        services.AddScoped<INotificationService, NotificationService>();

        services.Configure<KafkaOptions>(config.GetSection("Kafka"));
        services.AddHostedService<KafkaEmailConsumer>();

        return services;
    }

    public static async Task EnsureNotificationTablesCreatedAsync(this IServiceProvider services, CancellationToken ct = default)
    {
        const int maxAttempts = 5;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                using var scope = services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<NotificationDbContext>();

                await db.Database.EnsureCreatedAsync(ct);
                await db.Database.ExecuteSqlRawAsync("""
                    CREATE TABLE IF NOT EXISTS "NotificationLogs" (
                        "Id" uuid NOT NULL PRIMARY KEY,
                        "Recipient" character varying(256) NOT NULL,
                        "Subject" character varying(500) NOT NULL,
                        "Status" character varying(50) NOT NULL,
                        "SentAtUtc" timestamp with time zone NOT NULL,
                        "ErrorMessage" text
                    );
                    """, ct);

                return;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                using var logScope = services.CreateScope();
                var logger = logScope.ServiceProvider.GetService<ILogger<NotificationDbContext>>();
                logger?.LogWarning(ex, "Notification DB initialization attempt {Attempt}/{MaxAttempts} failed.", attempt, maxAttempts);

                if (attempt == maxAttempts)
                {
                    logger?.LogError(ex, "Notification DB initialization failed after {MaxAttempts} attempts.", maxAttempts);
                    return;
                }

                await Task.Delay(TimeSpan.FromSeconds(2), ct);
            }
        }
    }
}