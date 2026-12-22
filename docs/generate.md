# Generate

[← DevToolsHub](../README.md) · [Using the app](using-the-app.md)

Passwords, GUIDs, hashes and made-up data.

- [Password generator](#password-generator)
- [GUIDs](#guids)
- [Hashes and checksums](#hashes-and-checksums)
- [Test data and lorem ipsum](#test-data-and-lorem-ipsum)

## Password generator

Passwords of any length from 4 to 1024, with the kinds of characters you choose, your own set of symbols, no look-alike characters if you want, and at least one character of each kind. Shows the entropy in bits. Uses the operating system's secure random number generator.

![The password generator](images/passwords.png)

## GUIDs

New GUIDs, random (v4) or time-ordered (v7), in any format (with or without hyphens, braces, C# initializer), up to 1000 at a time. Paste a GUID to see its version, and for v7 when it was created.

## Hashes and checksums

MD5, SHA-1, SHA-256, SHA-384 and SHA-512 of text or of a file of any size, HMACs with a key, and a check against the checksum you expect.

![Hashes and checksums](images/hashes.png)

## Test data and lorem ipsum

Made-up rows (ids, GUIDs, names, emails at example.com, phones, companies, addresses, dates, amounts, IBANs and Portuguese NIFs with valid check digits) in English or Portuguese, as JSON, CSV, SQL Server `INSERT` or a C# list, with the column names you choose. And lorem ipsum by paragraphs, sentences or words.

**From your JSON** makes data in the shape of a sample you paste: one object or a list, with objects and lists inside. What each property holds is guessed from its name (English or Portuguese) and its value, and you can pick something else: a name, an address, a date, an IBAN, the sample's own values, the same code with other digits, or leave it out. Lists inside get as many items as you say. Numbers stay numbers of the same size, dates keep the sample's format, and the name and email of an object belong to the same person.

![An order with its customer and lines, made from a sample](images/fake-json.png)
