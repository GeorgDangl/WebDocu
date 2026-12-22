using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Dangl.WebDocumentation.Controllers;
using Dangl.WebDocumentation.Dtos;
using Dangl.WebDocumentation.Models;
using Dangl.WebDocumentation.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace Dangl.WebDocumentation.Tests.Controllers
{
    public class ProjectsControllerTests : IClassFixture<InMemoryControllerTestsFixture>
    {
        public ProjectsControllerTests(InMemoryControllerTestsFixture fixture)
        {
            UserManager = fixture.UserManager;
            fixture.Context.Database.EnsureDeleted();
            fixture.Context.Database.EnsureCreated();
        }

        private UserManager<ApplicationUser> UserManager { get; }

        private readonly Mock<IProjectsService> _projectsServiceMock = new Mock<IProjectsService>();
        private readonly Mock<IProjectFilesService> _projectFilesServiceMock = new Mock<IProjectFilesService>();
        private readonly Mock<IProjectVersionsService> _projectVersionsServiceMock = new Mock<IProjectVersionsService>();
        private readonly Mock<IDocuUserInfoService> _docuUserInfoService = new Mock<IDocuUserInfoService>();

        private ProjectsController GetController(bool enablePrivateProjectCdnCaching = false)
        {
            var controller = new ProjectsController(UserManager,
                _projectFilesServiceMock.Object,
                _projectVersionsServiceMock.Object,
                _projectsServiceMock.Object,
                _docuUserInfoService.Object,
                Options.Create(new AppSettings { EnablePrivateProjectCdnCaching = enablePrivateProjectCdnCaching }));
            controller.ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext()
            };
            return controller;
        }

        [Fact]
        public async Task ReturnUnauthorizedForExistingProjectWithoutAccess()
        {
            _projectsServiceMock.Setup(s => s.UserHasAccessToProjectAsync(It.IsAny<string>(), It.IsAny<Guid?>()))
                .Returns(Task.FromResult(false));
            _projectsServiceMock.Setup(s => s.ProjectExistsAsync("Dangl.PrivateDocumentation"))
                .Returns(Task.FromResult(true));

            var controller = GetController(enablePrivateProjectCdnCaching: true);
            var result = await controller.GetFile("Dangl.PrivateDocumentation", "1.0.0", "index.html");

            Assert.IsType<UnauthorizedResult>(result);
            Assert.Equal("private, no-store", controller.Response.Headers.CacheControl.ToString());
            _projectVersionsServiceMock.Verify(s => s.ProjectVersionExistsAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        [Theory]
        [InlineData("v1.0.0", true, false, false, 604800)]
        [InlineData("latest", true, false, false, 3600)]
        [InlineData("v1.0.0", true, true, false, 604800)]
        [InlineData("v1.0.0", false, true, false, null)]
        [InlineData("latest", false, true, false, null)]
        [InlineData("v1.0.0", false, true, true, 604800)]
        [InlineData("latest", false, true, true, 3600)]
        public async Task UploadedFilesAreSandboxedAndUseExpectedCachePolicy(string requestedVersion, bool isPublic,
            bool signedIn, bool enablePrivateProjectCdnCaching, int? maxAgeSeconds)
        {
            const string projectName = "DemoProject";
            const string resolvedVersion = "v1.0.0";
            var filePath = isPublic ? "index.html" : "image.svg";
            var contentType = isPublic ? "text/html" : "image/svg+xml";
            Guid? userId = signedIn ? Guid.NewGuid() : null;
            using var stream = new MemoryStream();
            _docuUserInfoService.Setup(s => s.GetCurrentUserIdOrNullAsync()).ReturnsAsync(userId);
            _projectsServiceMock.Setup(s => s.UserHasAccessToProjectAsync(projectName, userId)).ReturnsAsync(true);
            _projectsServiceMock.Setup(s => s.IsProjectPublicAsync(projectName)).ReturnsAsync(isPublic);
            _projectVersionsServiceMock.Setup(s => s.GetProjectVersionsAsync(projectName))
                .ReturnsAsync(new List<(string, bool, bool, DateTimeOffset?, long?, bool)>
                {
                    (resolvedVersion, false, false, null, null, false)
                });
            _projectFilesServiceMock.Setup(s => s.GetFileForProjectAsync(projectName, resolvedVersion, filePath))
                .ReturnsAsync(new ProjectFileDto { FileStream = stream, MimeType = contentType });

            var controller = GetController(enablePrivateProjectCdnCaching);
            var result = Assert.IsType<FileStreamResult>(await controller.GetFile(projectName, requestedVersion, filePath));

            Assert.Same(stream, result.FileStream);
            Assert.Equal(contentType, result.ContentType);
            Assert.Equal("sandbox allow-scripts allow-forms", controller.Response.Headers.ContentSecurityPolicy.ToString());
            Assert.Equal("nosniff", controller.Response.Headers.XContentTypeOptions.ToString());
            var cacheControl = controller.Response.GetTypedHeaders().CacheControl;
            Assert.Equal(maxAgeSeconds.HasValue, cacheControl.Public);
            Assert.Equal(!maxAgeSeconds.HasValue, cacheControl.Private);
            Assert.Equal(!maxAgeSeconds.HasValue, cacheControl.NoStore);
            Assert.Equal(maxAgeSeconds, cacheControl.MaxAge?.TotalSeconds);
        }

        [Fact]
        public async Task ReturnNotFoundForUnknownProjectWithoutAccess()
        {
            _projectsServiceMock.Setup(s => s.UserHasAccessToProjectAsync(It.IsAny<string>(), It.IsAny<Guid?>()))
                .Returns(Task.FromResult(false));
            _projectsServiceMock.Setup(s => s.ProjectExistsAsync("Dangl.UnknownDocumentation"))
                .Returns(Task.FromResult(false));

            var result = await GetController().GetFile("Dangl.UnknownDocumentation", "1.0.0", "index.html");

            Assert.IsType<NotFoundResult>(result);
        }

        [Fact]
        public async Task RedirectToEntryIfNoFilePathGiven()
        {
            _projectsServiceMock.Setup(s => s.UserHasAccessToProjectAsync(It.IsAny<string>(), It.IsAny<Guid?>()))
                .Returns(Task.FromResult(true));
            _projectFilesServiceMock.Setup(s => s.GetEntryFilePathForProjectAsync(It.IsAny<string>()))
                .Returns(Task.FromResult("index.html"));

            var controller = GetController();
            var result = await controller.GetFile("DemoProject", "v1.0.0", null);
            Assert.IsType<RedirectToActionResult>(result);
            Assert.Equal("private, no-store", controller.Response.Headers.CacheControl.ToString());
            var redirectResult = result as RedirectToActionResult;
            Assert.Equal("GetFile", redirectResult.ActionName);
            Assert.Equal("DemoProject", redirectResult.RouteValues["projectName"]);
            Assert.Equal("v1.0.0", redirectResult.RouteValues["version"]);
            Assert.Equal("index.html", redirectResult.RouteValues["pathToFile"]);
        }

        [Fact]
        public async Task RedirectToHigherVersionIfVersionNotPresent()
        {
            _projectsServiceMock.Setup(s => s.UserHasAccessToProjectAsync(It.IsAny<string>(), It.IsAny<Guid?>()))
                .Returns(Task.FromResult(true));
            _projectVersionsServiceMock.Setup(s => s.GetProjectVersionsAsync(It.IsAny<string>()))
                .Returns(Task.FromResult(new List<(string, bool, bool, DateTimeOffset?, long?, bool)> {("v1.0.0", false, false, null, null, false), ("v1.0.1", false, false, null, null, false) }));

            var controller = GetController();
            var result = await controller.GetFile("DemoProject", "v0.0.1", "index.html");
            Assert.IsType<RedirectToActionResult>(result);
            var redirectResult = result as RedirectToActionResult;
            Assert.Equal("GetFile", redirectResult.ActionName);
            Assert.Equal("DemoProject", redirectResult.RouteValues["projectName"]);
            Assert.Equal("v1.0.0", redirectResult.RouteValues["version"]);
            Assert.Equal("index.html", redirectResult.RouteValues["pathToFile"]);
        }

        [Fact]
        public async Task ReturnNotFoundIfVersionNotPresentAndNoHigherVersion()
        {
            _projectsServiceMock.Setup(s => s.UserHasAccessToProjectAsync(It.IsAny<string>(), It.IsAny<Guid?>()))
                .Returns(Task.FromResult(true));
            _projectVersionsServiceMock.Setup(s => s.GetProjectVersionsAsync(It.IsAny<string>()))
                .Returns(Task.FromResult(new List<(string, bool, bool, DateTimeOffset?, long?, bool)> { ("v1.0.0", false, false, null, null, false), ("v1.0.1", false, false, null, null, false) }));

            var controller = GetController();
            var result = await controller.GetFile("DemoProject", "v1.0.2", "index.html");
            Assert.IsType<NotFoundResult>(result);
        }

        [Fact]
        public async Task ReturnRedirectToIndexIfVersionCorrectButFileNotFound()
        {
            _projectsServiceMock.Setup(s => s.UserHasAccessToProjectAsync(It.IsAny<string>(), It.IsAny<Guid?>()))
                .Returns(Task.FromResult(true));
            _projectVersionsServiceMock.Setup(s => s.GetProjectVersionsAsync(It.IsAny<string>()))
                .Returns(Task.FromResult(new List<(string, bool, bool, DateTimeOffset?, long?, bool)> { ("v1.0.0", false, false, null, null, false), ("v1.0.1", false, false, null, null, false) }));
            _projectFilesServiceMock.Setup(s => s.GetEntryFilePathForProjectAsync(It.IsAny<string>()))
                .Returns(Task.FromResult("index.html"));

            var controller = GetController();
            var result = await controller.GetFile("DemoProject", "v1.0.0", "not_found.html");
            Assert.IsType<RedirectToActionResult>(result);
            var redirectResult = result as RedirectToActionResult;
            Assert.Equal("GetFile", redirectResult.ActionName);
            Assert.Equal("DemoProject", redirectResult.RouteValues["projectName"]);
            Assert.Equal("v1.0.0", redirectResult.RouteValues["version"]);
            Assert.Equal("index.html", redirectResult.RouteValues["pathToFile"]);
        }
    }
}
