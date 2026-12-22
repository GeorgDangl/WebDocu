using System;
using Microsoft.AspNetCore.Http;

namespace Dangl.WebDocumentation.Middleware
{
    public sealed class DocumentationHosting
    {
        public DocumentationHosting(AppSettings settings)
        {
            if (string.IsNullOrWhiteSpace(settings.DocumentationOrigin))
            {
                return;
            }

            DocumentationOrigin = ReadOrigin(settings.DocumentationOrigin, nameof(AppSettings.DocumentationOrigin));
            ApplicationOrigin = ReadOrigin(settings.BaseUrl, nameof(AppSettings.BaseUrl));
            if (string.Equals(DocumentationOrigin.IdnHost, ApplicationOrigin.IdnHost, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("DocumentationOrigin and BaseUrl must use different hostnames; cookies are not isolated by port.");
            }
        }

        public bool Enabled => DocumentationOrigin != null;
        public Uri DocumentationOrigin { get; }
        private Uri ApplicationOrigin { get; }

        public bool IsDocumentationHost(HostString host) => Matches(host, DocumentationOrigin);

        public bool IsApplicationHost(HostString host) => Matches(host, ApplicationOrigin);

        private static bool Matches(HostString host, Uri origin) => origin != null
            && string.Equals(host.Host, origin.IdnHost, StringComparison.OrdinalIgnoreCase)
            && (host.Port ?? 443) == origin.Port;

        private static Uri ReadOrigin(string value, string setting)
        {
            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
                || uri.Scheme != Uri.UriSchemeHttps || uri.HostNameType != UriHostNameType.Dns
                || uri.IdnHost.EndsWith('.') || uri.AbsolutePath != "/" || uri.UserInfo.Length != 0
                || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            {
                throw new InvalidOperationException($"{setting} must be an HTTPS origin with a hostname and no path, query, or fragment.");
            }

            return uri;
        }
    }
}