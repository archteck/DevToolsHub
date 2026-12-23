# Upgrade

[← DevToolsHub](../README.md) · [Using the app](using-the-app.md)

Moving a solution forward: to a newer .NET, out of .NET Framework, or to the `.slnx` format.

- [.sln to .slnx](#sln-to-slnx)
- [.NET upgrade](#net-upgrade)
- [.NET Framework migration](#net-framework-migration)

## .sln to .slnx

Every classic `.sln` under the workspace, with its projects, solution folders and configurations, and whether a `.slnx` already sits next to it. **Convert** (one, or all at once) writes the XML `.slnx` with the SDK's own `dotnet sln migrate` (.NET SDK 9.0.200 or later; Visual Studio 17.13 or later opens it), so it comes out as Visual Studio would write it, and shows it. The `.sln` stays until you **Delete** it, once the `.slnx` opens fine.

![A .sln converted to .slnx](images/sln-to-slnx.png)

## .NET upgrade

What to change to move a repository to a newer .NET, such as `net8.0` to `net11.0`. Each repository shows the versions it is on and whether Microsoft still supports them.

**Done for you** lists what the tool writes, each part with a tick: the target framework of the projects and of `Directory.Build.props`, the SDK of `global.json`, the Microsoft packages that follow the .NET version (EF Core, ASP.NET Core, Extensions), `dotnet-ef` in the tool manifest, the SDK version in pipelines and workflows, and the .NET images of Dockerfiles. **Find the newest** asks your feeds for the last patch. Every file shows as a diff first; all of them are written or none, with Undo. **Check it** then opens **Ready for a PR** at the repository, to build it and run its tests.

**By hand** has the breaking changes from .NET 8 to 11 that touch this repository: the tool looks for the packages and the code each one is about, links to the lines, and to Microsoft's page. It is a short list of the ones that matter most in web apps, services and EF Core, and the complete lists are one click away. **Copy as a checklist** gives it all as Markdown for a work item.

![The files that change and the breaking changes that touch the code](images/dotnet-upgrade.png)

## .NET Framework migration

What keeps a .NET Framework solution from modern .NET, and which project to start with. It only reads: no file changes and nothing is built. Once a project is on modern .NET, **.NET upgrade** takes it from there.

**In this order** lists the .NET Framework projects so that each one comes after the ones it references, the easiest first, and says why the first one is first. A DLL taken from another project's `bin` folder counts as a reference. Each project has its steps: libraries that others still need are built for both (`net48;net11.0`) until the last one moves, and a web project gets a new ASP.NET Core project next to it.

**In the way** has what the project uses that modern .NET doesn't have, or has in another way, with the lines:

- **Rewrite**: nothing like it exists, such as Web Forms, ASMX, Workflow Foundation, Remoting, MSMQ, LINQ to SQL and ReportViewer.
- **Change**: there is a direct replacement, such as MVC, Web API, `HttpContext.Current`, `Global.asax`, WCF, Windows services, EF6, `System.Data.SqlClient` and `ConfigurationManager`.
- **Convert**: only files take another format, such as `packages.config`, `web.config` and the old project file.

It also lists the DLLs referenced by file, and the packages whose version in use only has a .NET Framework build. That is read from the packages already downloaded, so restore the solution first; packages that aren't on the computer are left out. **Copy the plan** gives everything as a Markdown checklist.

The tool looks for names in the code, without compiling it: it covers what matters most in web sites, services and libraries, not every API that is gone. Building a project for the new framework shows the rest.

![A solution in the order to move it, and what is in the way of one project](images/framework-migration.png)
