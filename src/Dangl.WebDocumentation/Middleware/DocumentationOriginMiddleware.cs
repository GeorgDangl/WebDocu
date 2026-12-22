using System.Threading.Tasks;
using Dangl.Identity.Client.Mvc.Configuration;
using Dangl.WebDocumentation.Controllers;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.Extensions.Options;

namespace Dangl.WebDocumentation.Middleware
{
    public sealed class DocumentationOriginMiddleware
    {
        private readonly RequestDelegate _next;
        private readonly DocumentationHosting _hosting;
        private readonly IOptionsMonitor<OpenIdConnectOptions> _openIdOptions;

        public DocumentationOriginMiddleware(RequestDelegate next, DocumentationHosting hosting,
            IOptionsMonitor<OpenIdConnectOptions> openIdOptions)
        {
            _next = next;
            _hosting = hosting;
            _openIdOptions = openIdOptions;
        }

        public Task Invoke(HttpContext context)
        {
            var request = context.Request;
            var action = context.GetEndpoint()?.Metadata.GetMetadata<ControllerActionDescriptor>();
            var isUploadedFile = action?.ControllerTypeInfo.AsType() == typeof(ProjectsController)
                && action.MethodInfo.Name == nameof(ProjectsController.GetFile);

            if (request.IsHttps && _hosting.IsDocumentationHost(request.Host))
            {
                if (isUploadedFile)
                {
                    context.Features.Set(_hosting);
                    return _next(context);
                }

                // The authentication middleware, not MVC, handles this path.
                var options = _openIdOptions.Get(AuthenticationConstants.OPEN_ID_LOGIN_SCHEME);
                if (context.GetEndpoint() == null && request.Path == options.CallbackPath
                    && (HttpMethods.IsGet(request.Method) || HttpMethods.IsPost(request.Method)))
                {
                    context.Response.Headers.CacheControl = "private, no-store";
                    return _next(context);
                }
            }
            else if (request.IsHttps && _hosting.IsApplicationHost(request.Host))
            {
                if (!isUploadedFile)
                {
                    return _next(context);
                }

                context.Response.Headers.CacheControl = "private, no-store";
                context.Response.Redirect(_hosting.DocumentationOrigin.GetLeftPart(System.UriPartial.Authority)
                    + request.GetEncodedPathAndQuery());
                return Task.CompletedTask;
            }

            context.Response.Headers.CacheControl = "private, no-store";
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return Task.CompletedTask;
        }
    }
}