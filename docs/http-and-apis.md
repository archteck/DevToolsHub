# HTTP and APIs

[← DevToolsHub](../README.md) · [Using the app](using-the-app.md)

Sending requests, generating API clients and taking URLs apart. The `.http` files tool was the HttpFileUI app and the API client generator was KiotaUiClient.

- [.http files](#http-files)
- [API client generator](#api-client-generator)
- [URL parser](#url-parser)

## .http files

Opens, edits (with colours) and sends the requests of `.http` files, in the Visual Studio syntax plus the REST Client and Rider extras. Environments from `http-client.env.json`, user secrets, named requests whose responses feed the next request, curl export, and new files from an OpenAPI description: one file, one per tag (controller) or one per request, in a folder you pick. **Close file** and the **✕** next to the folder forget them. Was the HttpFileUI app.

![Sending a request from a .http file](images/http.png)

## API client generator

A front end for [Microsoft Kiota](https://github.com/microsoft/kiota): generates, updates and refreshes API clients from an OpenAPI URL or file, picks the endpoints in a tree, reads an existing `kiota-lock.json` (Refresh empties the output folder first, so it asks and lists the files Kiota didn't write), remembers recent clients and shows the equivalent `kiota` command for scripts or CI. Was the KiotaUiClient app.

![API client generator](images/kiota.png)

## URL parser

A URL or a query string in parts: scheme, host (and its IDN form), port, path segments, fragment, and the query parameters decoded. Edit, add or remove parameters and copy the URL built again; a parameter that holds a URL (`redirect_uri`, `returnUrl`) opens in turn.
