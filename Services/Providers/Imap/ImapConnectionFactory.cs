using MailArchiver.Models;
using MailArchiver.Services;
using MailArchiver.Services.MailProviders;
using MailKit.Net.Imap;
using MailKit.Security;
using Microsoft.Extensions.Options;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace MailArchiver.Services.Providers.Imap
{
    /// <summary>
    /// Factory for creating, connecting, and authenticating IMAP clients.
    /// Handles SSL/TLS→STARTTLS fallback, SASL PLAIN→auto authentication,
    /// certificate validation, and reconnection logic.
    /// </summary>
    public class ImapConnectionFactory
    {
        private readonly ILogger<ImapConnectionFactory> _logger;
        private readonly MailSyncOptions _mailSyncOptions;
        private readonly BatchOperationOptions _batchOptions;
        private readonly IMailProviderRegistry _mailProviderRegistry;
        private readonly INetworkMailProxyFactory _networkMail;
        private readonly IMailEndpointDiscoveryService? _discovery;
        private readonly IMailDomainProfileStore? _profiles;

        public ImapConnectionFactory(
            ILogger<ImapConnectionFactory> logger,
            IOptions<MailSyncOptions> mailSyncOptions,
            IOptions<BatchOperationOptions> batchOptions,
            IMailProviderRegistry mailProviderRegistry,
            INetworkMailProxyFactory networkMail, IMailEndpointDiscoveryService? discovery = null, IMailDomainProfileStore? profiles = null)
        {
            _logger = logger;
            _mailSyncOptions = mailSyncOptions.Value;
            _batchOptions = batchOptions.Value;
            _mailProviderRegistry = mailProviderRegistry;
            _networkMail = networkMail;
            _discovery = discovery;
            _profiles = profiles;
        }

        /// <summary>
        /// Creates a new ImapClient instance without protocol logging.
        /// </summary>
        public ImapClient CreateImapClient(string accountName)
        {
            var client = new ImapClient();
            return client;
        }

        /// <summary>
        /// Extracts the authentication username from an account.
        /// </summary>
        public static string GetAuthenticationUsername(MailAccount account)
        {
            return account.Username ?? account.EmailAddress;
        }

        /// <summary>
        /// Connects to an IMAP server with SSL/TLS, falling back to STARTTLS if the initial
        /// SSL handshake fails.
        /// </summary>
        public async Task ConnectWithFallbackAsync(ImapClient client, string server, int port, bool useSSL, string accountName)
        {
            await _networkMail.ConnectAsync(client, server, port, async cancellationToken =>
            {
                if (!useSSL)
                {
                    await client.ConnectAsync(server, port, SecureSocketOptions.None, cancellationToken);
                    return;
                }

                try
                {
                    await client.ConnectAsync(server, port, SecureSocketOptions.SslOnConnect, cancellationToken);
                }
                catch (SslHandshakeException sslEx)
                {
                    try
                    {
                        await client.ConnectAsync(server, port, SecureSocketOptions.StartTls, cancellationToken);
                    }
                    catch (Exception fallbackEx)
                    {
                        throw new AggregateException("Both SSL/TLS and STARTTLS connection attempts failed", sslEx, fallbackEx);
                    }
                }
            });
        }

        /// <summary>
        /// Authenticates the IMAP client. For MSA accounts uses OAuth2 bearer token;
        /// for all other accounts tries SASL PLAIN first, then falls back to auto-negotiation.
        /// </summary>
        public async Task AuthenticateClientAsync(ImapClient client, MailAccount account)
        {
            var module = _mailProviderRegistry.For(account);
            await module.AuthenticateIncomingAsync(client, account);
        }

        public async Task ConnectAccountAsync(ImapClient client, MailAccount account)
        {
            if (_discovery is not null) await _discovery.DiscoverAsync(account);
            var module = _mailProviderRegistry.For(account);
            var endpoint = module.GetIncomingEndpoint(account);
            account.ImapServer = endpoint.Host;
            account.ImapPort = endpoint.Port;
            client.ServerCertificateValidationCallback = ServerCertificateValidationCallback;
            var step = "IMAP connect";
            try
            {
                var socketOptions = endpoint.SocketOptions ?? (endpoint.UseSsl
                    ? (endpoint.Port == 143 ? SecureSocketOptions.StartTls : SecureSocketOptions.SslOnConnect)
                    : SecureSocketOptions.None);
                await _networkMail.ConnectAsync(client, endpoint.Host, endpoint.Port,
                    token => client.ConnectAsync(endpoint.Host, endpoint.Port, socketOptions, token));
                step = "IMAP authenticate";
                await module.AuthenticateIncomingAsync(client, account);
            }
            catch (Exception ex)
            {
                ex.Data[MailConnectionFailurePolicy.ImapStepKey] = step;
                if (_profiles is not null) await _profiles.RecordAttemptAsync(account, false, false, MailConnectionFailurePolicy.Classify(ex).Code.ToString());
                throw;
            }
            if (_profiles is not null) await _profiles.RecordAttemptAsync(account, false, true);
        }

        /// <summary>
        /// Reconnects the IMAP client by disconnecting, delaying, and re-establishing
        /// the connection with authentication.
        /// </summary>
        public async Task ReconnectClientAsync(ImapClient client, MailAccount account)
        {
            try
            {
                if (client.IsConnected)
                {
                    await client.DisconnectAsync(true);
                }

                // Use the configurable pause between batches as reconnection delay
                if (_batchOptions.PauseBetweenBatchesMs > 0)
                {
                    await Task.Delay(_batchOptions.PauseBetweenBatchesMs);
                }

                _logger.LogInformation("Reconnecting to IMAP server for account {AccountName}", account.Name);
                await ConnectAccountAsync(client, account);
                _logger.LogInformation("Successfully reconnected to IMAP server for account {AccountName}", account.Name);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to reconnect to IMAP server for account {AccountName}", account.Name);
                throw new InvalidOperationException("Failed to reconnect to IMAP server", ex);
            }
        }

        /// <summary>
        /// Validates the server certificate based on the IgnoreSelfSignedCert setting.
        /// Accepts self-signed certificates and name mismatches when configured to do so.
        /// </summary>
        public bool ServerCertificateValidationCallback(object sender, X509Certificate certificate, X509Chain chain, SslPolicyErrors sslPolicyErrors)
        {
            // A trusted certificate remains acceptable when only the online revocation
            // service is unavailable. Name mismatches and trust-chain errors stay blocked.
            if (MailCertificatePolicy.IsAccepted(sslPolicyErrors, chain))
            {
                return true;
            }

            // If we're configured to ignore self-signed certificates and the only error is
            // that the certificate is untrusted (which is typical for self-signed certs),
            // then accept the certificate
            if (_mailSyncOptions.IgnoreSelfSignedCert &&
                (sslPolicyErrors == SslPolicyErrors.RemoteCertificateChainErrors ||
                 sslPolicyErrors == SslPolicyErrors.RemoteCertificateNameMismatch))
            {
                // Additional check: if it's a chain error, verify it's specifically a self-signed certificate
                if (sslPolicyErrors == SslPolicyErrors.RemoteCertificateChainErrors && chain.ChainStatus.Length > 0)
                {
                    // Check if the chain status indicates a self-signed certificate
                    bool isSelfSigned = chain.ChainStatus.All(status =>
                        status.Status == X509ChainStatusFlags.UntrustedRoot ||
                        status.Status == X509ChainStatusFlags.PartialChain ||
                        status.Status == X509ChainStatusFlags.RevocationStatusUnknown);

                    if (isSelfSigned)
                    {
                        _logger.LogDebug("Accepting self-signed certificate for IMAP server");
                        return true;
                    }
                }
                else if (sslPolicyErrors == SslPolicyErrors.RemoteCertificateNameMismatch)
                {
                    _logger.LogDebug("Accepting certificate with name mismatch for IMAP server (IgnoreSelfSignedCert=true)");
                    return true;
                }
            }

            // Log the certificate validation error
            _logger.LogWarning("Certificate validation failed for IMAP server: {SslPolicyErrors}", sslPolicyErrors);
            return false;
        }
    }
}
