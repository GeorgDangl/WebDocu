using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Threading.Tasks;
using Dangl.Identity.Client.Mvc.Configuration;
using Dangl.WebDocumentation.Dtos;
using Dangl.WebDocumentation.Middleware;
using Dangl.WebDocumentation.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Moq;
using Xunit;

namespace Dangl.WebDocumentation.Tests.Middleware
{
    public class DocumentationOriginTests
    {
        [Theory]
        [InlineData("https://admin.example.test:444")]
        [InlineData("http://pages.example.test")]
        [InlineData("https://pages.example.test/path")]
        public void InvalidDocumentationOriginIsRejected(string origin)
        {
            Assert.Throws<InvalidOperationException>(() => new DocumentationHosting(new AppSettings
            {
                BaseUrl = "https://admin.example.test",
                DocumentationOrigin = origin
            }));
        }

        [Fact]
        public async Task IsolatedHostServesFilesAndChallengesForPrivateDocsButDoesNotServeAdmin()
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string>
            {
                ["BaseUrl"] = "https://admin.example.test",
                ["DocumentationOrigin"] = "https://pages.example.test",
                ["Data:DanglDocuSqlConnection:ConnectionString"] = "Server=unused;Database=WebDocuTest;Connect Timeout=1",
                ["DanglIdentityBaseUrl"] = "https://identity.example.test",
                ["DanglIdentityClientId"] = "test-client",
                ["DanglIdentityRequiredScope"] = "test-scope"
            }).Build();
            var projects = new Mock<IProjectsService>();
            projects.Setup(service => service.UserHasAccessToProjectAsync("Public", null)).ReturnsAsync(true);
            projects.Setup(service => service.IsProjectPublicAsync("Public")).ReturnsAsync(true);
            projects.Setup(service => service.ProjectExistsAsync("Private")).ReturnsAsync(true);
            var files = new Mock<IProjectFilesService>();
            files.Setup(service => service.GetFileForProjectAsync("Public", "1.0", "index.html"))
                .ReturnsAsync(() => new ProjectFileDto { FileStream = new MemoryStream(new byte[] { 65 }), MimeType = "text/html" });
            var versions = new Mock<IProjectVersionsService>();
            versions.Setup(service => service.GetProjectVersionsAsync("Public"))
                .ReturnsAsync(new List<(string, bool, bool, DateTimeOffset?, long?, bool)> { ("1.0", false, false, null, null, false) });

            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Configuration["ApplicationInsights:ConnectionString"] =
                "InstrumentationKey=00000000-0000-0000-0000-000000000000;IngestionEndpoint=https://127.0.0.1:1/";
            var startup = new Startup(builder.Environment) { Configuration = configuration };
            startup.ConfigureServices(builder.Services);
            builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
            builder.Services.RemoveAll<IHostedService>();
            builder.Services.AddControllers().AddApplicationPart(typeof(Startup).Assembly);
            builder.Services.AddSingleton(projects.Object);
            builder.Services.AddSingleton(files.Object);
            builder.Services.AddSingleton(versions.Object);
            builder.Services.AddSingleton(Mock.Of<IDocuUserInfoService>());
            builder.Services.PostConfigure<OpenIdConnectOptions>(AuthenticationConstants.OPEN_ID_LOGIN_SCHEME, options =>
            {
                options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(new OpenIdConnectConfiguration
                {
                    AuthorizationEndpoint = "https://identity.example.test/authorize"
                });
            });

            await using var app = builder.Build();
            app.UseRouting();
            app.UseMiddleware<DocumentationOriginMiddleware>();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapDefaultControllerRoute();
            var cancellationToken = TestContext.Current.CancellationToken;
            await app.StartAsync(cancellationToken);
            using var client = app.GetTestClient();
            var authSchemes = app.Services.GetRequiredService<IAuthenticationSchemeProvider>();
            var cookieScheme = await authSchemes.GetDefaultAuthenticateSchemeAsync();
            var cookie = app.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(cookieScheme.Name).Cookie;
            Assert.StartsWith("__Host-", cookie.Name);
            Assert.Null(cookie.Domain);
            Assert.Equal("/", cookie.Path);
            Assert.Equal(CookieSecurePolicy.Always, cookie.SecurePolicy);
            using var legacy = await client.GetAsync("https://admin.example.test/Projects/Public/1.0/index.html?a=1", cancellationToken);
            Assert.Equal(HttpStatusCode.Redirect, legacy.StatusCode);
            Assert.Equal("https://pages.example.test/Projects/Public/1.0/index.html?a=1", legacy.Headers.Location.ToString());
            Assert.True(legacy.Headers.CacheControl.NoStore);

            using var uploaded = await client.GetAsync("https://pages.example.test/Projects/Public/1.0/index.html", cancellationToken);
            Assert.Equal(HttpStatusCode.OK, uploaded.StatusCode);
            Assert.Equal("A", await uploaded.Content.ReadAsStringAsync(cancellationToken));
            Assert.False(uploaded.Headers.Contains("Content-Security-Policy"));

            foreach (var path in new[] { "/Admin", "/Account/Login", "/Projects/DeleteBetaVersions/Public", "/Projects/Public/Download/1.0" })
            {
                using var blocked = await client.GetAsync("https://pages.example.test" + path, cancellationToken);
                Assert.Equal(HttpStatusCode.NotFound, blocked.StatusCode);
            }
            using var unknownHost = await client.GetAsync("https://other.example.test/Projects/Public/1.0/index.html", cancellationToken);
            Assert.Equal(HttpStatusCode.NotFound, unknownHost.StatusCode);

            using var login = await client.GetAsync("https://pages.example.test/Projects/Private/1.0/index.html", cancellationToken);
            Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
            Assert.Equal("identity.example.test", login.Headers.Location.Host);
            Assert.Equal("https://pages.example.test/signin-oidc", QueryHelpers.ParseQuery(login.Headers.Location.Query)["redirect_uri"].ToString());
            Assert.True(login.Headers.CacheControl.NoStore);
        }
    }
}