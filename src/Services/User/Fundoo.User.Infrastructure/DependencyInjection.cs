using Confluent.Kafka;
using Fundoo.User.Application.Abstractions;
using Fundoo.User.Application.Auth;
using Fundoo.User.Infrastructure.Messaging;
using Fundoo.User.Infrastructure.Notifications;
using Fundoo.User.Infrastructure.Persistence;
using Fundoo.User.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Fundoo.User.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddUserInfrastructure(this IServiceCollection services, IConfiguration config)
    {
        var jwt = config.GetSection("Jwt").Get<JwtOptions>()
                  ?? throw new InvalidOperationException("Jwt section is missing.");
        if (jwt.SigningKey.Length < 32)
            throw new InvalidOperationException("Jwt:SigningKey must be at least 32 characters.");

        var connectionString = config.GetConnectionString("UserDb")
                  ?? throw new InvalidOperationException("ConnectionStrings:UserDb is missing.");

        services.AddDbContext<UserDbContext>(o =>
            o.UseNpgsql(connectionString, npgsql =>
                npgsql.MigrationsAssembly(typeof(UserDbContext).Assembly.FullName)));

        services.AddSingleton(jwt);
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddSingleton<IPasswordHasher, Pbkdf2PasswordHasher>();
        services.AddScoped<ITokenService, JwtTokenService>();
        services.AddScoped<IAuthService, AuthService>();

        // ---- 2FA (TOTP) ----
        var twoFactor = config.GetSection("TwoFactor").Get<TwoFactorOptions>() ?? new TwoFactorOptions();
        var totpOptions = new TotpOptions { Issuer = config["TwoFactor:Issuer"] ?? "Fundoo" };
        services.AddSingleton(twoFactor);
        services.AddSingleton(totpOptions);
        services.AddSingleton<ISecretProtector, AesGcmSecretProtector>();
        services.AddSingleton<ITotpService, TotpService>();
        services.AddScoped<ITwoFactorChallengeService, JwtTwoFactorChallengeService>();
        services.AddScoped<ITwoFactorService, TwoFactorService>();

        // ---- SSO (Google) ----
        var google = config.GetSection("Google").Get<GoogleOptions>() ?? new GoogleOptions();
        services.AddSingleton(google);
        services.AddSingleton<IGoogleTokenValidator, GoogleTokenValidator>();
        services.AddScoped<IExternalLoginService, ExternalLoginService>();

        // ---- Notification transport: "Kafka" (default) ya "Http" (OAuth client_credentials) ----
        var transport = config["Notification:Transport"] ?? "Kafka";
        if (transport.Equals("Http", StringComparison.OrdinalIgnoreCase))
        {
            var serviceAuth = config.GetSection("ServiceAuth").Get<ServiceAuthOptions>() ?? new ServiceAuthOptions();
            if (string.IsNullOrWhiteSpace(serviceAuth.TokenEndpoint) || string.IsNullOrWhiteSpace(serviceAuth.ClientId)
                || string.IsNullOrWhiteSpace(serviceAuth.ClientSecret))
                throw new InvalidOperationException(
                    "ServiceAuth:TokenEndpoint, ClientId and ClientSecret are required when Notification:Transport is Http.");

            var baseUrl = config["Notification:BaseUrl"]
                          ?? throw new InvalidOperationException("Notification:BaseUrl is missing.");

            services.AddSingleton(serviceAuth);
            services.AddHttpClient(ClientCredentialsTokenProvider.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(5));
            services.AddSingleton<ClientCredentialsTokenProvider>();
            services.AddTransient<ClientCredentialsHandler>();

            services.AddHttpClient<IEmailNotifier, NotificationApiEmailNotifier>(c =>
            {
                c.BaseAddress = new Uri(baseUrl);
                c.Timeout = TimeSpan.FromSeconds(5);
            })
                .AddHttpMessageHandler<ClientCredentialsHandler>()
                .AddStandardResilienceHandler();
        }
        else
        {
            var kafka = config.GetSection("Kafka").Get<KafkaOptions>() ?? new KafkaOptions();
            services.AddSingleton(kafka);

            var producerConfig = new ProducerConfig
            {
                BootstrapServers = kafka.BootstrapServers,
                Acks = Acks.All,
                EnableIdempotence = true,
                MessageTimeoutMs = 5000
            };

            if (!string.IsNullOrWhiteSpace(kafka.ApiKey))
            {
                producerConfig.SecurityProtocol = SecurityProtocol.SaslSsl;
                producerConfig.SaslMechanism = SaslMechanism.Plain;
                producerConfig.SaslUsername = kafka.ApiKey;
                producerConfig.SaslPassword = kafka.ApiSecret;
            }

            services.AddSingleton<IProducer<string, string>>(_ =>
                new ProducerBuilder<string, string>(producerConfig).Build());

            services.AddScoped<IEmailNotifier, KafkaEmailNotifier>();
        }

        services.AddScoped<IResetTokenService, JwtResetTokenService>();
        services.AddScoped<IForgotPasswordService, ForgotPasswordService>();

        return services;
    }

    public static async Task EnsureUserTablesCreatedAsync(this IServiceProvider services, CancellationToken ct = default)
    {
        const int maxAttempts = 5;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                using var scope = services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<UserDbContext>();

                // EnsureCreated only creates tables when the DB has no tables yet;
                // CREATE TABLE IF NOT EXISTS guarantees tables exist even when sharing a DB.
                await db.Database.EnsureCreatedAsync(ct);
                await db.Database.ExecuteSqlRawAsync("""
                    CREATE TABLE IF NOT EXISTS "Users" (
                        "Id" uuid NOT NULL PRIMARY KEY,
                        "CreatedAtUtc" timestamp with time zone NOT NULL,
                        "Email" character varying(256) NOT NULL,
                        "FirstName" text NOT NULL,
                        "GoogleSubject" character varying(255),
                        "IsActive" boolean NOT NULL,
                        "LastName" text NOT NULL,
                        "NormalizedEmail" character varying(256) NOT NULL,
                        "PasswordHash" text NOT NULL,
                        "RecoveryCodeHashes" text,
                        "Role" character varying(50) NOT NULL DEFAULT 'User',
                        "TwoFactorEnabled" boolean NOT NULL,
                        "TwoFactorFailedCount" integer NOT NULL,
                        "TwoFactorLastStep" bigint NOT NULL,
                        "TwoFactorLockedUntilUtc" timestamp with time zone,
                        "TwoFactorSecret" text,
                        "UpdatedAtUtc" timestamp with time zone NOT NULL
                    );

                    ALTER TABLE "Users" ADD COLUMN IF NOT EXISTS "Role" character varying(50) NOT NULL DEFAULT 'User';

                    CREATE UNIQUE INDEX IF NOT EXISTS "IX_Users_GoogleSubject" ON "Users" ("GoogleSubject");
                    CREATE UNIQUE INDEX IF NOT EXISTS "IX_Users_NormalizedEmail" ON "Users" ("NormalizedEmail");

                    CREATE TABLE IF NOT EXISTS "PasswordResetTokens" (
                        "Id" uuid NOT NULL PRIMARY KEY,
                        "ExpiresAtUtc" timestamp with time zone NOT NULL,
                        "TokenHash" text NOT NULL,
                        "UsedAtUtc" timestamp with time zone,
                        "UserId" uuid NOT NULL
                    );
                    """, ct);

                return;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                using var logScope = services.CreateScope();
                var logger = logScope.ServiceProvider.GetService<ILogger<UserDbContext>>();
                logger?.LogWarning(ex, "User DB initialization attempt {Attempt}/{MaxAttempts} failed.", attempt, maxAttempts);

                if (attempt == maxAttempts)
                {
                    logger?.LogError(ex, "User DB initialization failed after {MaxAttempts} attempts.", maxAttempts);
                    return;
                }

                await Task.Delay(TimeSpan.FromSeconds(2), ct);
            }
        }
    }
}