# HTTP and APIs

[← DevToolsHub](../README.md) · [Using the app](using-the-app.md)

Sending requests, generating API clients and taking URLs apart, and seeing who can call the endpoints of your own apps. The `.http` files tool was the HttpFileUI app and the API client generator was KiotaUiClient.

- [.http files](#http-files)
- [API client generator](#api-client-generator)
- [Endpoint map](#endpoint-map)
- [URL parser](#url-parser)

## .http files

Opens, edits (with colours) and sends the requests of `.http` files, in the Visual Studio syntax plus the REST Client and Rider extras. Environments from `http-client.env.json`, user secrets, named requests whose responses feed the next request, curl export, and new files from an OpenAPI description: one file, one per tag (controller) or one per request, in a folder you pick. **Close file** and the **✕** next to the folder forget them. Was the HttpFileUI app.

![Sending a request from a .http file](images/http.png)

## API client generator

A front end for [Microsoft Kiota](https://github.com/microsoft/kiota): generates, updates and refreshes API clients from an OpenAPI URL or file, picks the endpoints in a tree, reads an existing `kiota-lock.json` (Refresh empties the output folder first, so it asks and lists the files Kiota didn't write), remembers recent clients and shows the equivalent `kiota` command for scripts or CI. Was the KiotaUiClient app.

![API client generator](images/kiota.png)

## Endpoint map

Every route and page of the ASP.NET Core and Blazor apps under the workspace folder, with what protects each one: controllers, minimal APIs, Razor Pages, Blazor pages, SignalR hubs, gRPC services, health checks and OpenAPI. The projects an app references are read with it. It only reads the source: nothing is built, run or changed.

| Authorization | Means |
|---|---|
| **Not defined** | Nothing asks for a login, and nothing says it is open on purpose. These come first |
| **Can't tell** | The code doesn't settle it: a policy with its own code (`RequireAssertion`) or that isn't in the solution, a filter that may check the user, a rule inside an `if`, a method of a package |
| **Browser only** | `[Authorize]` on a Blazor WebAssembly page: the user can get around it, so the API has to check too |
| **Anonymous** | Open on purpose, with `AllowAnonymous` |
| **Protected** | `[Authorize]`, `RequireAuthorization` or the fallback policy, with a policy that refuses users who aren't signed in |

It follows groups (`MapGroup`), your own extension methods and `Startup`, base classes, `_Imports.razor`, the conventions of Razor Pages, filters for all controllers, and policies. The rules are the ones ASP.NET Core has: `AllowAnonymous` wins over any `[Authorize]`, the fallback policy only covers what has neither, and an `[Authorize]` page needs `AuthorizeRouteView` when the Blazor router is interactive.

Pick an endpoint to see why, and **Open code** to go to its line, in the editor picked in the [stack trace](dotnet-projects.md#stack-trace) tool. Filter by authorization, app or text, and export the list as CSV.

A few things aren't read, and the tool says so under the list when it finds them: middleware of your own that checks users, endpoints that packages such as FastEndpoints add, code under `#if DEBUG`, and .NET Framework projects. **Protected** means that a login is asked for, not that the right people pass: the roles and policies are yours to check.

![The endpoints of an app, the ones with no authorization first](images/endpoint-map.png)

## URL parser

A URL or a query string in parts: scheme, host (and its IDN form), port, path segments, fragment, and the query parameters decoded. Edit, add or remove parameters and copy the URL built again; a parameter that holds a URL (`redirect_uri`, `returnUrl`) opens in turn.
