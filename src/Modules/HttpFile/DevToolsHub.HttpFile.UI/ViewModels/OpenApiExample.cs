namespace DevToolsHub.HttpFile.UI.ViewModels;

/// <summary>Two versions of a made-up bookstore, for "Try an example".</summary>
internal static class OpenApiExample
{
    public const string Old = """
        openapi: 3.0.3
        info: { title: Bookstore, version: "1.0" }
        paths:
          /books:
            get:
              operationId: GetBooks
              parameters:
                - { name: genre, in: query, schema: { type: string } }
                - { name: page, in: query, schema: { type: integer, format: int32 } }
              responses:
                '200':
                  description: The books
                  content: { application/json: { schema: { type: array, items: { $ref: '#/components/schemas/Book' } } } }
            post:
              operationId: CreateBook
              requestBody:
                required: true
                content: { application/json: { schema: { $ref: '#/components/schemas/NewBook' } } }
              responses:
                '201':
                  description: The new book
                  content: { application/json: { schema: { $ref: '#/components/schemas/Book' } } }
          /books/{id}:
            get:
              operationId: GetBook
              parameters: [{ name: id, in: path, required: true, schema: { type: integer, format: int32 } }]
              responses:
                '200':
                  description: The book
                  content: { application/json: { schema: { $ref: '#/components/schemas/Book' } } }
            delete:
              operationId: DeleteBook
              parameters: [{ name: id, in: path, required: true, schema: { type: integer, format: int32 } }]
              responses: { '204': { description: Deleted } }
        components:
          schemas:
            Book:
              type: object
              required: [id, title, price]
              properties:
                id: { type: integer, format: int32 }
                title: { type: string }
                price: { type: number, format: double }
                isbn: { type: string }
                format: { type: string, enum: [Paper, Ebook] }
            NewBook:
              type: object
              required: [title]
              properties:
                title: { type: string, maxLength: 200 }
                isbn: { type: string }
                price: { type: number, format: double }
        """;

    public const string New = """
        openapi: 3.1.0
        info: { title: Bookstore, version: "2.0" }
        paths:
          /books:
            get:
              operationId: GetBooks
              parameters:
                - { name: genre, in: query, schema: { type: string } }
                - { name: page, in: query, schema: { type: integer, format: int32 } }
                - { name: author, in: query, schema: { type: string } }
              responses:
                '200':
                  description: The books
                  content: { application/json: { schema: { type: array, items: { $ref: '#/components/schemas/Book' } } } }
            post:
              operationId: CreateBook
              requestBody:
                required: true
                content: { application/json: { schema: { $ref: '#/components/schemas/NewBook' } } }
              responses:
                '201':
                  description: The new book
                  content: { application/json: { schema: { $ref: '#/components/schemas/Book' } } }
          /books/{id}:
            get:
              operationId: GetBook
              parameters: [{ name: id, in: path, required: true, schema: { type: integer, format: int32 } }]
              responses:
                '200':
                  description: The book
                  content: { application/json: { schema: { $ref: '#/components/schemas/Book' } } }
          /authors:
            get:
              operationId: GetAuthors
              responses:
                '200':
                  description: The authors
                  content: { application/json: { schema: { type: array, items: { type: string } } } }
        components:
          schemas:
            Book:
              type: object
              required: [id, title, price]
              properties:
                id: { type: integer, format: int32 }
                title: { type: string }
                price: { type: string }
                isbn: { type: [string, 'null'] }
                format: { type: string, enum: [Paper, Ebook, Audio] }
                pages: { type: integer, format: int32 }
            NewBook:
              type: object
              required: [title, isbn]
              properties:
                title: { type: string, maxLength: 120 }
                isbn: { type: string }
                price: { type: number, format: double }
        """;
}
