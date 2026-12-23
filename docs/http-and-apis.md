# HTTP and APIs

[← DevToolsHub](../README.md) · [Using the app](using-the-app.md)

Sending requests, generating API clients, comparing versions of an API and taking URLs apart, and seeing who can call the endpoints of your own apps. The `.http` files tool was the HttpFileUI app and the API client generator was KiotaUiClient.

- [.http files](#http-files)
- [API client generator](#api-client-generator)
- [Compare APIs](#compare-apis)
- [Endpoint map](#endpoint-map)
- [URL parser](#url-parser)

## .http files

Opens, edits (with colours) and sends the requests of `.http` files, in the Visual Studio syntax plus the REST Client and Rider extras. Environments from `http-client.env.json`, user secrets, named requests whose responses feed the next request, curl export, and new files from an OpenAPI description: one file, one per tag (controller) or one per request, in a folder you pick. When `https://localhost` fails because its certificate isn't trusted, **Trust the certificate** runs `dotnet dev-certs https --trust`, after asking: it changes the certificates your user trusts. **Accept localhost certificates**, under **More**, only affects this tool. **Close file** and the **✕** next to the folder forget them. Was the HttpFileUI app.

![Sending a request from a .http file](images/http.png)

**History** has the last 50 responses since the app opened, from every file: pick one to see its body, headers and request again. **Compare** shows what changed since the last time you sent the same request, or against any other response of the history. Both are only in memory: responses can have tokens and personal data, so they are never written to disk, and closing the app forgets them. **Clear** forgets them now.

![What changed between two responses of the same request](images/http-compare.png)

## API client generator

A front end for [Microsoft Kiota](https://github.com/microsoft/kiota): generates, updates and refreshes API clients from an OpenAPI URL or file, picks the endpoints in a tree, reads an existing `kiota-lock.json` (Refresh empties the output folder first, so it asks and lists the files Kiota didn't write), remembers recent clients and shows the equivalent `kiota` command for scripts or CI. Was the KiotaUiClient app.

![API client generator](images/kiota.png)

## Compare APIs

Two versions of an OpenAPI description (files or addresses, JSON or YAML, 2.0 to 3.2), and what the new one does to a client written for the old one, generated with Kiota or not. Drop both files on the window to compare them, the old one first. The descriptions are only read: the API isn't called.

**As in main** compares the file of the new version with the same file in the main branch, before you open the pull request. A branch, a tag or a commit can also be written, as git does: `v1.2.0:docs/openapi.json`. The file has to be in git: one that only the build makes isn't there.

![A description next to the one the main branch has](images/openapi-main.png)

| | Means | Such as |
|---|---|---|
| **Breaks clients** | A call that works today fails, or loses something | An operation or property removed, another type, a new required parameter, a login where there was none |
| **May break** | Calls go through, but the client may trip on the answer, or stop compiling once it is generated again | A new enum value or a null in an answer, a schema with another name, something deprecated |
| **Safe** | Only an addition, or the API became less strict | A new operation, an optional parameter, a longer maximum length |

The same change can be safe one way and not the other: a new enum value is fine in what clients send and may break them in what they receive, so requests and responses are judged apart. A change in a schema that many operations use is one line, with the operations it reaches. Different ways to describe the same thing (`nullable` in 3.0 and a list of types in 3.1, `allOf` or the properties written out) aren't changes, and `/v1/books` is compared with `/v2/books` when each description has only one of them.

**Export** copies or saves the list as Markdown, for the pull request or for who uses the API.

It compares what the descriptions say, not what the API does. It doesn't follow references to other files, and webhooks and callbacks aren't compared: a note under the list says so when there are any. Links, tags and examples aren't looked at, and an OpenAPI 3.0 `nullable: true` next to an `allOf` without a `type` isn't seen.

![What breaks the clients of a bookstore API](images/openapi-compare.png)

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

Pick an endpoint to see why, and **Open code** to go to its line, in the editor picked in the [stack trace](build-and-diagnose.md#stack-trace) tool. Filter by authorization, app or text, and export the list as CSV.

**Since main** shows only what your branches change, uncommitted changes included, against the commit where each one left the main branch: the endpoints that ask for less than before come first, then the new ones, the removed ones, and the ones with another role or policy. The old code is read from git into a temporary folder, which is deleted at the end; your files and branches aren't touched.

![The endpoints a branch opens, adds and removes](images/endpoint-changes.png)

**Fine as it is** takes an endpoint you looked at out of the list and the counts, such as a health check that anyone can call. It comes back when its route, its method or what protects it changes. **Marked as fine** shows them, to look at one again.

A few things aren't read, and the tool says so under the list when it finds them: middleware of your own that checks users, endpoints that packages such as FastEndpoints add, code under `#if DEBUG`, and .NET Framework projects. **Protected** means that a login is asked for, not that the right people pass: the roles and policies are yours to check.

![The endpoints of an app, the ones with no authorization first](images/endpoint-map.png)

## URL parser

A URL or a query string in parts: scheme, host (and its IDN form), port, path segments, fragment, and the query parameters decoded. Edit, add or remove parameters and copy the URL built again; a parameter that holds a URL (`redirect_uri`, `returnUrl`) opens in turn.
