# Build and diagnose

[← DevToolsHub](../README.md) · [Using the app](using-the-app.md)

Building, testing and finding out what went wrong: coverage, pipelines, stack traces, logs, dependency injection and what a DLL was built from. Test coverage was the CollectorUI app.

- [Test coverage](#test-coverage)
- [Stack trace](#stack-trace)
- [Clean bin and obj](#clean-bin-and-obj)
- [Azure Pipelines](#azure-pipelines)
- [Dependency injection](#dependency-injection)
- [.NET assembly info](#net-assembly-info)
- [Log viewer](#log-viewer)

## Test coverage

Opens a solution, finds its test projects, runs them with coverage and makes the HTML report with ReportGenerator. Keeps the history of each project, with a trend chart, and warns when a test project has no coverage package: **Add the package** lists the ones that work with the way its tests run, and adds the one you pick with `dotnet add package`. Was the CollectorUI app (its database is copied over the first time).

![Test coverage](images/coverage.png)

**Failed tests.** When a test fails, the report is made all the same, and **Failed tests** has each one with its message and a button to its line in your editor. The exception is `coverlet.msbuild`, which writes no coverage when a test fails: the tool says so, and what it shows is from the run before.

**Your changes.** After a run, the lines that your branch adds or changes (what isn't committed too) and that no test runs, file by file, with a button to each. The branch is compared with the point where it left the main one, with `git` and without a fetch. A changed file that no report has is named below the list.

![The changed lines that no test runs](images/coverage-changes.png)

## Stack trace

Paste a .NET exception from a log, the event viewer or a yellow error page. The async and compiler-made parts go (`<CloseAsync>d__4.MoveNext()` becomes `CloseAsync`), inner exceptions show as **Caused by**, and **Only my code** hides the calls of .NET and libraries. A text with several exceptions shows each with its own calls, and the same one again and again only once, with how many times it is there. **Copy clean** copies the short version for a work item or a message.

A line with a file and line number opens it in Visual Studio, VS Code or Rider, whichever is installed. A path from a build server is looked up in the workspace folder by its last folders and name.

![An exception without the async noise, with links to the code](images/stack-trace.png)

## Clean bin and obj

The `bin` and `obj` folders of every project of the workspace, with their size and when they were last built, the biggest first. Tick the ones to delete, all of them, or the ones **Not built for a month**. Only folders next to a project file are listed, never a link, and never one with files git tracks. They are deleted for good after a confirmation, and the next build makes them again; a folder in use by a running app is reported.

![The bin and obj folders of the workspace, with their size](images/clean-output.png)

## Azure Pipelines

Writes an `azure-pipelines.yml` from a few options, starting from what the repository has: its solution, `global.json`, tests, code coverage and the project to publish. Pick when it runs, the agent, and the environments to deploy to: an IIS website, a Windows service, an Azure App Service, or steps of your own. Each environment has its own stage, its Library variable group and the branch that may deploy to it, and its variables can fill `appsettings.json` (`ConnectionStrings.Default` for `ConnectionStrings: Default`).

For a repository that already has a pipeline, it says in plain words when it runs, where and what it uses, and warns about what is old or unsafe: hosted images that no longer exist, old tasks, passwords written in the file. The text is yours to edit; **Changes** shows it against the file, and nothing is saved until you say so.

Nothing is sent anywhere. The environments, variable groups and service connections are made in Azure DevOps, with the names you wrote here.

![A pipeline with a staging environment](images/azure-pipelines.png)

## Dependency injection

What the constructors of each app ask for, compared with what its start registers, for the mistakes that only show up while the app runs. It covers web apps, Windows services and other workers, Blazor and console apps under the workspace folder, with the projects they reference. It only reads the source: nothing is built, run or changed.

| State | Means |
|---|---|
| **Not registered** | Something asks for it and nothing registers it ("Unable to resolve service for type..."). It says who asks, and what is close: a class that implements it, a method that registers it and that nobody calls, a registration with another key |
| **Scoped in singleton** | A scoped service, such as a `DbContext`, kept by a singleton, a hosted service or a middleware, also through transient ones. In Development .NET refuses it; in production one object is shared by every request |
| **Can't tell** | The code doesn't settle it: it is only registered inside an `if`, or it may be registered by a package, by reflection or by another container |
| **Registered** | With its lifetime, where it is registered and who asks for it |

It follows `Program.cs` or `Startup`, your own extension methods and modules, `AddDbContext` and its factories, typed `HttpClient`s, keyed and open generic services, and `ServiceDescriptor`. What asks for services: registered classes, hosted services, controllers, minimal API handlers, Razor Pages, `@inject`, SignalR hubs, gRPC services, middleware, filters, MediatR handlers, and `GetRequiredService`.

Pick a service to see why and what usually solves it, and **Open** to go to the line, in the editor picked in the [stack trace](#stack-trace) tool. Filter by state, app or text, and export the list as CSV. **Fine as it is** takes one you looked at out of the list and the counts, until its state or its reason changes; **Marked as fine** shows those.

An app that scans its assemblies for services (Scrutor, reflection) or uses another container (Autofac) shows **can't tell** where others show **not registered**: the list below the services says which call it was. Code under `#if` is read as in a Release build, `GetService` isn't checked because it may give null on purpose, and .NET Framework projects aren't read.

![Services nobody registered and scoped ones in singletons, with what solves them](images/dependency-injection.png)

## .NET assembly info

Open or drop a DLL or EXE (from the IIS site folder, say) to see its assembly, file and product versions, target framework, Debug or Release, platform, strong name and references. The files are only read, never loaded.

Open or drop a **published folder** (an IIS site, a Windows service) to see all its assemblies in a table, with the subfolders. The ones to look at come first:

- a **Debug** build among the others;
- a file **older than what another one asks for**, which can fail to load when it is needed: what is left when only some files were copied;
- an x86 file next to x64 ones, which one process can't load together.

Pick one to see all its versions (the product version often has the commit it was built from) and its references. Microsoft's assemblies are hidden unless there is something to look at in them, and **Copy as CSV** copies the table for Excel. It compares what each file says it needs with what is next to it: it doesn't know about binding redirects, or about what is missing.

![A published folder with a Debug build and an old file](images/assembly-folder.png)

## Log viewer

Logs as a table: Serilog text files (`.txt`, `.log`), and JSON logs from Serilog (compact/CLEF and JSON), the ASP.NET Core JSON console logger, NLog and log4net JSON, Seq exports. Message templates are filled in; pick an event for its exception, properties and JSON.

**Finding the time.** **From** and **to** take `14:30` (that time on every day of the log), `2026-12-23 14:30`, `23/12 14:30`, `23/12`, `today 9:00`, `yesterday`, or `-15m`, `-2h`, `-1d` back from the newest event. What you type is part of it: until `15:00` has all of that minute. The chart above the list shows the events over time, with the errors in red: click a bar, or drag over several, to see only that time. Click **Time**, **Level** or **Source** to order the list, and again for the other way around; newest first is remembered.

![An hour of a log: the chart shows when the errors were](images/log-time.png)

**Finding the event.** The list filters by level (with counts), to events with an exception, and by text: words, `"exact text"`, `Property=value`, `Property==value` for the whole value, `-word` to leave out, or a regular expression with **Regex**. The right button on an event, or **Filter by...**, makes the filter from its time, level, source, file or a property such as the request id. **What happened around it** shows the 100 events before and after it, also those the filters hide. **F8** and **Shift+F8** go to the next and the previous error. **Repeated** counts together the messages that only differ in numbers and ids. **Export** copies or saves the events shown.

![A Serilog file in the log viewer, showing only the errors](images/json-logs.png)

**Saved filters.** Keep the search, the levels and the times with a name, and use them again in any log: `-1h` is always the last hour of the log that is open. The button shows the name of the filter in use. Saving with the same name replaces it. Only what you typed and picked is saved, in the settings file of the app, and nothing of the log.

![The saved filters of the log viewer](images/log-filters.png)

**The whole request.** On an event that says which request it is of, **The whole request** shows everything the log has of that request, in every file that is open and whatever the filters: how long after the start each event came, how long after the one before it, and a bar with where in the request that wait was. The longest wait stands out: the time went on what the event after it says, more often than not. **Back to the results** goes back to the list, or to **Queries** if you came from there. It goes by `RequestId`, `TraceId` (`@tr` in Serilog's compact JSON) or `CorrelationId`, so with the logs of two apps open it also shows what one asked the other, if both write the trace id. A text log only has them if its `outputTemplate` does: add `{TraceId}` (Serilog 3.1 or later) or `{RequestId}`.

It isn't only for APIs: **Same id...** does the same with any property of the event whose name ends in `Id`, such as the `JobId` of a Windows service or an `OrderId`, as long as the app writes it in each event.

![A request that failed: 2.6 of its 4.3 seconds were one wait](images/log-request.png)

**Before and after a deploy.** In **Deploy**, type when it was, click the chart, or pick one of the times the app started, if the log has them (the right button on an event also takes you there). Every different error of the log is then **new**, **more often**, **the same**, **less often** or **gone**, with how many there were before and after and how many an hour; a click shows its events. More and less often have to show both by the hour and next to how much the app logged, so a quiet night or a busy morning doesn't count as a change, and small differences are left as the same. **Maybe gone** is an error that hasn't come back but was too rare to be sure: look again with more of the log. It only knows the days that are open, and says so when there is less log before the deploy than after it.

![The errors before and after a deploy: one is new and one comes more often](images/log-deploy.png)

**Without private data.** Before a log goes to a ticket or to an AI assistant, tick **Replace private data**: the picked event shows, and **Copy** and **Export** give, made-up names in the place of passwords, tokens and keys, emails, IP addresses, ids, people, servers, phones, cards and the values of queries. The same value always has the same name while the log is open (`user-1`, `order-2`, `user1@example.com`), so the events can still be followed, and times, levels, status codes and stack traces stay. With **Your words...** you add others, such as the name of your company or of a project, which are replaced inside other words too. The list and the file stay as they are, and nothing leaves your computer.

It goes by the names of the properties and the shape of the values, so it is a guess: read the result before you share it. It doesn't know a name that only shows up in the middle of a sentence, nor numbers of one or two digits.

![An error ready to share, with made-up names in it](images/log-private.png)

**From the log to the code.** On an event with an exception, **Go to the code** opens it in [stack trace](#stack-trace), where each line of your code opens in the editor. On a query of EF Core, **Open the SQL** takes it to [SQL formatter](data-and-sql.md#sql-formatter), with its values in it.

**Queries** counts together the EF Core queries that only differ in their values, for the time and the filters you picked: how many times each ran, how long it took in all and its slowest run. One that ran 10 times or more in one request (or in one second, when the log doesn't say which request) is marked: that is often a query inside a loop (N+1). EF Core logs its queries as `Information`; if there are none, look at the level of `Microsoft.EntityFrameworkCore.Database.Command` in the app's `appsettings.json`.

![The queries of a log: the slowest, and one that ran 24 times in a second](images/log-queries.png)

**Requests** counts together the requests to each endpoint (`GET /api/orders/{id}`), for the time and the filters you picked: how many, how long they took on average, the slowest one, and how many were answered with a 5xx. Click a title to order by it, and pick a row for its slowest request; from there, **The whole request** shows where its time went, and **Show these requests** lists them all. It reads the event that Serilog's `app.UseSerilogRequestLogging()` writes for each request, or the one of ASP.NET Core itself (`Information`, from `Microsoft.AspNetCore.Hosting.Diagnostics`); with both, each request counts once. Numbers and GUIDs in a path are taken as ids, but a name in it (`/books/dune`) makes an endpoint of its own. WebSockets, such as the ones of Blazor Server, count but have no time: they are open for as long as the page is.

![The endpoints of an API: the slowest on average, and how many requests failed](images/log-requests.png)

**Silences** shows when an app stopped writing, and when it started again. It is made for Windows services, which can stop without an error: **Went down** is an app that started again and never said that it was stopping (a crash, a killed process); **Restarted** is one that did say it; **Silent** is one that wrote nothing for a while and then went on; and **Nothing since** is one whose log ends while the others that are open go on. Click what it said last to see what came right before and after, of that app alone. **Longer than usual** goes by the pace of each log; pick a length to choose it yourself. If the log has other days, it says how much the app usually writes at that time, so a quiet night isn't taken for a problem.

It knows that an app started or is stopping from what the .NET host writes (`Application started`, `Application is shutting down`), or from messages like `Service started`. If your log has neither, the silences are still there, but not why. A service that had nothing to do and one that was stuck look the same: one line now and then that says it is alive tells them apart.

![A Windows service that went down for almost two hours](images/log-silences.png)

**Marked.** While you look for what happened, mark the events that matter (**Mark**, or **Ctrl+M**) and write a note on each. **Marked** has them in order, with the time between them, and **Copy all** copies them with your notes as text for a work item, or as Markdown in **More**. With **Replace private data**, the notes go without it too. The marks stay when you pick other days or open another log, but only in memory: copy or save them before you close the app.

![The marked events, with notes, ready to copy](images/log-marked.png)

**A log for each day.** **Open folder...**, or a folder dropped on the window, reads the files of a folder where an app writes a new log every day (`app-20261223.log`) as one log, by the date in their names, or the one they were written if there is none. It starts with the last 3 days; pick today, 7 or 30 days, or a single day, and if you type a date that wasn't read it offers to read it. **Overview** has each day hour by hour, and every different error with how often and when it happened, and which ones only appeared on the last day. A click on a day, an hour or an error shows its events. **Open...** also takes several files, to read the logs of two apps as one.

![Three days of logs: errors by hour, and the one that is new](images/log-overview.png)

**Follow** reads what the app adds to a file every second, like `tail -f`, scrolling to the newest event (half-written lines wait for their end; a file that starts over is read again). Following keeps the newest 200,000 events (or that many more than the log had when it was opened, if it was already bigger), so it can stay on for days. Files that are still being written can be opened. Several files are followed together, by time, and a folder also goes on in the new file that the app starts at midnight or when one gets too big (unless you picked a single day).

![Following a Serilog file as the app writes it](images/json-logs-follow.png)

A file over 200 MB opens at its last 50 MB, and several files or a folder at their newest 200 MB; the line at the top says when something was left out. A big log takes memory: 150 MB of files took about 650 MB while they were read, and 350 MB once the window was in the background.

A text log has no fixed format: it is whatever `outputTemplate` the app gives Serilog. The usual ones (Serilog's own for files and the console, and most lines that start with a time and a level, also from NLog and log4net) are worked out from the lines. The lines after an event, such as the SQL of EF Core or a stack trace, go with it. If times, levels or sources are read wrong, press **Format**, paste the `outputTemplate` (or the line of `Program.cs` or `appsettings.json` that sets it) and press Enter: each `{Property}` in it can then be searched with `Property=value`. The template is remembered, and a log it doesn't fit is read as if there was none. A text log only has what the template writes: properties that aren't in it are not in the file.

![A Serilog text file, with the event that failed and its exception](images/text-logs.png)
