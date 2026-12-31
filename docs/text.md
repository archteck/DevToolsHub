# Text

[← DevToolsHub](../README.md) · [Using the app](using-the-app.md)

JSON, YAML, XML, regular expressions, diffs, cron expressions and lists.

- [JSON formatter](#json-formatter)
- [JSON ⇄ YAML](#json--yaml)
- [JSON ⇄ table](#json--table)
- [Regex tester](#regex-tester)
- [Compare texts](#compare-texts)
- [Cron expressions](#cron-expressions)
- [XML and XPath](#xml-and-xpath)
- [Text and lists](#text-and-lists)

## JSON formatter

Formats (2 or 4 spaces), minifies and sorts JSON as you paste it. Accepts comments and trailing commas, and says on which line an error is. **JSONPath** queries it as you type (`$..id`, `$.items[0]`, `$..book[?@.price < 10].title`, with `length()`, `count()`, `match()` and `search()`), showing where each match is; **Copy matches** gives them as one JSON array.

## JSON ⇄ YAML

JSON to YAML and YAML to JSON, the direction picked from what you paste: Azure DevOps pipelines, docker-compose, OpenAPI files. Reads comments, block and flow styles, `|` and `>` texts, anchors and `<<` merges and several documents; plain values follow YAML 1.2, so `yes` stays text. Says on which line YAML goes wrong. Its own reader: no YAML package.

![An Azure DevOps pipeline turned into JSON](images/json-yaml.png)

## JSON ⇄ table

Paste a JSON list, or an answer of an API with lists inside, to see it as a table. Objects inside a row become columns (`author.name`), and lists stay as JSON in their cell. **Copy for Excel** writes the numbers as your computer does, so `12.5` doesn't turn into a date where decimals have a comma, and puts an apostrophe before text that Excel would run as a formula. **CSV** copies or saves it with commas and dots, or with the semicolons that Excel expects on such a computer.

Click the title of a column to order the rows by it, again for the other way round, and a third time to go back to how they came. The copies, the files and the JSON have the rows as the table shows them. Numbers and dates go by their value, `item 9` comes before `item 10`, and empty cells stay at the end.

Paste cells copied from Excel, or open a CSV, to get the JSON: the separator is found by itself, numbers, `true` and `false` become values, empty cells become `null`, and `author.name` becomes an object again. What would lose something stays text: `0070`, codes like `12E4`, and numbers with more than 18 digits.

![An answer of an API as a table](images/json-table.png)

## Regex tester

.NET regular expressions with the options (ignore case, multiline...), matches highlighted in the text, named and numbered groups, replace with `$1`/`${name}`, and the pattern copied as a C# string. Runs with a timeout.

![Regex tester](images/regex.png)

## Compare texts

Line by line diff of two texts or files (open or drop them, two at once fills both sides), ignoring case or whitespace if you want, with only the changes and some context or everything. In a changed line the words that changed are highlighted, so one new value in a long connection string stands out.

![Compare texts with the changed words highlighted](images/text-diff.png)

## Cron expressions

What a cron expression means in plain English and its next runs in local time. 5 fields, 6 with seconds first (Hangfire, Quartz) or 7 with the year last (Quartz), names like `MON`, macros like `@daily`, and the `L`, `W` and `#` of Quartz (last day, nearest weekday, third Friday). Quartz counts the days of the week from 1 (Sunday) and the others from 0, so `2` is Monday in one and Tuesday in the other: an expression with a year, or with seconds and a `?`, is read as Quartz, and the tool says which way it read it. A map of the next seven days shows the hours it runs in.

![A cron expression, the hours it runs in and its next runs](images/cron.png)

## XML and XPath

Formats or minifies XML (`.csproj`, `web.config`, `.resx`, SOAP) and runs XPath on it, with the document's namespaces ready to use (the default one as `x:`).

## Text and lists

Case for each line (camelCase, PascalCase, snake_case, kebab-case, CONSTANT_CASE...), sort, remove duplicates or empty lines, trim, number; counts of characters, words, lines and bytes. **Undo** and **Redo** (Ctrl+Z, Ctrl+Y) go back and forward through what you typed and what the buttons did. **Compare lists** shows what is only in A, only in B and in both.
