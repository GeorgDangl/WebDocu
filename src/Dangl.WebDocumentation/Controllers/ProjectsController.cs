using System;
using System.Linq;
using System.Threading.Tasks;
using Dangl.Identity.Client.Mvc.Configuration;
using Dangl.WebDocumentation.Middleware;
using Dangl.WebDocumentation.Models;
using Dangl.WebDocumentation.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace Dangl.WebDocumentation.Controllers
{
    public class ProjectsController : Controller
    {
        private readonly IProjectFilesService _projectFilesService;
        private readonly IProjectVersionsService _projectVersionsService;
        private readonly IProjectsService _projectsService;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly IDocuUserInfoService _docuUserInfoService;
        private readonly AppSettings _appSettings;

        public ProjectsController(UserManager<ApplicationUser> userManager,
            IProjectFilesService projectFilesService,
            IProjectVersionsService projectVersionsService,
            IProjectsService projectsService,
            IDocuUserInfoService docuUserInfoService,
            IOptions<AppSettings> appSettings)
        {
            _projectFilesService = projectFilesService;
            _projectVersionsService = projectVersionsService;
            _projectsService = projectsService;
            _userManager = userManager;
            _docuUserInfoService = docuUserInfoService;
            _appSettings = appSettings.Value;
        }

        /// <summary>
        /// Returns a requested file for the project if the user has access or the project is public.
        /// </summary>
        /// <param name="projectName"></param>
        /// <param name="version"></param>
        /// <param name="pathToFile"></param>
        /// <returns></returns>
        [HttpGet]
        [Route("Projects/{projectName}/{version}/{*pathToFile}")]
        public async Task<IActionResult> GetFile(string projectName, string version, string pathToFile)
        {
            Response.Headers.CacheControl = "private, no-store";
            ViewData["Section"] = "Home";
            var userId = await _docuUserInfoService.GetCurrentUserIdOrNullAsync();
            var hasProjectAccess = await _projectsService.UserHasAccessToProjectAsync(projectName, userId);
            if (!hasProjectAccess)
            {
                if (await _projectsService.ProjectExistsAsync(projectName))
                {
                    if (User.Identity.IsAuthenticated)
                    {
                        return Forbid();
                    }
                    else
                    {
                        if (HttpContext.Features.Get<DocumentationHosting>() != null)
                        {
                            var returnUrl = Request.PathBase + Request.Path + Request.QueryString;
                            return Challenge(new AuthenticationProperties { RedirectUri = returnUrl }, AuthenticationConstants.OPEN_ID_LOGIN_SCHEME);
                        }

                        return Unauthorized();
                    }
                }

                return NotFound();
            }

            if (string.IsNullOrWhiteSpace(pathToFile))
            {
                // If not pathToFile is given, the response should redirect to the entry point for the project
                var pathToEntryPoint = await _projectFilesService.GetEntryFilePathForProjectAsync(projectName);
                return RedirectToAction(nameof(GetFile), new {projectName, version, pathToFile = pathToEntryPoint});
            }

            var availableVersions = await _projectVersionsService.GetProjectVersionsAsync(projectName);
            var requestsLatestVersion = string.Equals(version, "latest", StringComparison.CurrentCultureIgnoreCase);
            if (requestsLatestVersion)
            {
                version = availableVersions.Select(av => av.version).FirstOrDefault();
            }
            else
            {
                if (!availableVersions.Any(av => av.version == version))
                {
                    // This makes sure that deleted earlier versions, e.g. prerelease versions,
                    // do not return 404 after they're deleted but get redirect to the next available version
                    var versionsOrderer = new SemanticVersionsOrderer(availableVersions.Select(av => av.version).ToList());
                    var nextHigherVersion = versionsOrderer.GetNextHigherVersionOrNull(version);
                    if (nextHigherVersion == null)
                    {
                        return NotFound();
                    }

                    return RedirectToAction(nameof(GetFile), new { projectName, version = nextHigherVersion, pathToFile });
                }
            }

            var isPublic = await _projectsService.IsProjectPublicAsync(projectName);
            var projectFile = await _projectFilesService.GetFileForProjectAsync(projectName, version, pathToFile);
            if (projectFile == null)
            {
                var pathToEntryPoint = await _projectFilesService.GetEntryFilePathForProjectAsync(projectName);
                if (pathToEntryPoint == pathToFile)
                {
                    return NotFound();
                }
                return RedirectToAction(nameof(GetFile), new {projectName, version, pathToFile = pathToEntryPoint});
            }

            // Uploaded documents must execute in an opaque origin, not the application's origin.
            if (HttpContext.Features.Get<DocumentationHosting>() == null)
            {
                Response.Headers.ContentSecurityPolicy = "sandbox allow-scripts allow-forms";
            }
            Response.Headers.XContentTypeOptions = "nosniff";

            if (isPublic || _appSettings.EnablePrivateProjectCdnCaching)
            {
                Response.GetTypedHeaders().CacheControl = new CacheControlHeaderValue
                {
                    Public = true,
                    MaxAge = requestsLatestVersion ? TimeSpan.FromHours(1) : TimeSpan.FromDays(7)
                };
            }

            return File(projectFile.FileStream, projectFile.MimeType);
        }
    }
}
