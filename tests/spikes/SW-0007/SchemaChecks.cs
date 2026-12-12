internal static class SchemaChecks
{
    private const string Draft = "https://json-schema.org/draft/2020-12/schema";
    private const string SchemaErrorMessage = "The schema is invalid or uses unsupported features.";
    private const string OutputErrorMessage = "The output does not conform to the schema.";

    private const string ObjectMembers = """
        "type": "object",
        "properties": { "value": { "type": "string" } },
        "required": [ "value" ],
        "additionalProperties": false
    """;

    private const string FullSchema = """
    {
      "$schema": "https://json-schema.org/draft/2020-12/schema",
      "type": "object",
      "properties": {
        "status": { "type": "string", "enum": [ "ready", "done" ] },
        "score": { "type": "number", "minimum": 0, "maximum": 1 },
        "count": { "type": "integer", "minimum": 0 },
        "tags": {
          "type": "array",
          "items": { "type": "string" },
          "minItems": 1,
          "maxItems": 2
        },
        "scores": {
          "type": "object",
          "additionalProperties": { "type": "number", "minimum": 0, "maximum": 1 }
        },
        "note": { "type": [ "string", "null" ] },
        "flag": { "type": "boolean" },
        "changes": {
          "type": "array",
          "items": {
            "type": "object",
            "properties": {
              "op": { "enum": [ "add", "remove" ] },
              "extra": {}
            },
            "required": [ "op", "extra" ],
            "additionalProperties": false
          }
        }
      },
      "required": [
        "status", "score", "count", "tags", "scores", "note", "flag", "changes"
      ],
      "additionalProperties": false
    }
    """;

    private const string ValidOutput = """
    {
      "status": "ready",
      "score": 1,
      "count": 2,
      "tags": [ "a" ],
      "scores": { "trust": 0.5 },
      "note": null,
      "flag": true,
      "changes": [ { "op": "add", "extra": {} } ]
    }
    """;

    public static void Run()
    {
        AcceptValidContracts();
        RejectInvalidRootSchemas();
        RejectInvalidNestedSchemas();
        RejectUnsupportedKeywords();
        RejectInvalidOutputs();
        RejectDuplicateAndMalformedJson();
        RejectInexactNumbers();
    }

    private static void AcceptValidContracts()
    {
        Accept(Root(ObjectMembers), """{ "value": "ok" }""");
        Accept(FullSchema, ValidOutput);
        Accept(FullSchema, """
        {
          "status": "done",
          "score": 1e-28,
          "count": 0.0,
          "tags": [ "a", "b" ],
          "scores": {},
          "note": "text",
          "flag": false,
          "changes": []
        }
        """);
        Accept(FullSchema, """
        {
          "status": "ready",
          "score": 1.0000000000000000000000000000,
          "count": 1e2,
          "tags": [ "a" ],
          "scores": { "trust": 1 },
          "note": "text",
          "flag": true,
          "changes": [ { "op": "remove", "extra": [ 1, null ] } ]
        }
        """);
    }

    private static void RejectInvalidRootSchemas()
    {
        RejectSchema("{}");
        RejectSchema(null!);
        RejectSchema(Root("""
            "properties": { "value": { "type": "string" } },
            "required": [ "value" ],
            "additionalProperties": false
        """));
        RejectSchema(Root("""
            "type": "array",
            "properties": { "value": { "type": "string" } },
            "required": [ "value" ],
            "additionalProperties": false
        """));
        RejectSchema("""
        {
          "type": "object",
          "properties": { "value": { "type": "string" } },
          "required": [ "value" ],
          "additionalProperties": false
        }
        """);
        RejectSchema("""
        {
          "$schema": "https://json-schema.org/draft-07/schema#",
          "type": "object",
          "properties": { "value": { "type": "string" } },
          "required": [ "value" ],
          "additionalProperties": false
        }
        """);
        RejectSchema(Root("""
            "type": "object",
            "properties": {},
            "required": [ "value" ],
            "additionalProperties": false
        """));
        RejectSchema(Root("""
            "type": "object",
            "required": [ "value" ],
            "additionalProperties": false
        """));
        RejectSchema(Root("""
            "type": "object",
            "properties": { "value": { "type": "string" } },
            "required": [],
            "additionalProperties": false
        """));
        RejectSchema(Root("""
            "type": "object",
            "properties": { "value": { "type": "string" } },
            "additionalProperties": false
        """));
        RejectSchema(Root("""
            "type": "object",
            "properties": { "value": { "type": "string" } },
            "required": [ "missing" ],
            "additionalProperties": false
        """));
        RejectSchema(Root("""
            "type": "object",
            "properties": { "value": { "type": "string" } },
            "required": [ "value" ],
            "additionalProperties": true
        """));
        RejectSchema(Root("""
            "type": "object",
            "properties": { "value": { "type": "string" } },
            "required": [ "value" ]
        """));
        RejectSchema(Root("""
            "type": "object",
            "properties": { "value": { "type": "string" } },
            "required": [ "value", "value" ],
            "additionalProperties": false
        """));
    }

    private static void RejectInvalidNestedSchemas()
    {
        RejectSchema(Root("""
            "type": "object",
            "properties": { "value": { "type": "date" } },
            "required": [ "value" ],
            "additionalProperties": false
        """));
        RejectSchema(Root("""
            "type": "object",
            "properties": { "value": { "type": [] } },
            "required": [ "value" ],
            "additionalProperties": false
        """));
        RejectSchema(Root("""
            "type": "object",
            "properties": { "value": { "type": [ "string", "string" ] } },
            "required": [ "value" ],
            "additionalProperties": false
        """));
        RejectSchema(Root("""
            "type": "object",
            "properties": {
              "value": { "type": "string", "$schema": "https://json-schema.org/draft/2020-12/schema" }
            },
            "required": [ "value" ],
            "additionalProperties": false
        """));
        RejectSchema(Root("""
            "type": "object",
            "properties": { "value": { "type": "string", "enum": [] } },
            "required": [ "value" ],
            "additionalProperties": false
        """));
        RejectSchema(Root("""
            "type": "object",
            "properties": { "value": { "type": "string", "enum": [ "a", "a" ] } },
            "required": [ "value" ],
            "additionalProperties": false
        """));
        RejectSchema(Root("""
            "type": "object",
            "properties": { "value": { "type": "number", "minimum": "0" } },
            "required": [ "value" ],
            "additionalProperties": false
        """));
        RejectSchema(Root("""
            "type": "object",
            "properties": { "value": { "type": "number", "minimum": 2, "maximum": 1 } },
            "required": [ "value" ],
            "additionalProperties": false
        """));
        RejectSchema(Root("""
            "type": "object",
            "properties": {
              "value": { "type": "array", "items": { "type": "string" }, "minItems": -1 }
            },
            "required": [ "value" ],
            "additionalProperties": false
        """));
        RejectSchema(Root("""
            "type": "object",
            "properties": {
              "value": { "type": "array", "items": { "type": "string" }, "minItems": 1.5 }
            },
            "required": [ "value" ],
            "additionalProperties": false
        """));
        RejectSchema(Root("""
            "type": "object",
            "properties": {
              "value": { "type": "array", "items": { "type": "string" }, "minItems": 2, "maxItems": 1 }
            },
            "required": [ "value" ],
            "additionalProperties": false
        """));
        RejectSchema(Root("""
            "type": "object",
            "properties": { "value": { "type": "array", "items": [ { "type": "string" } ] } },
            "required": [ "value" ],
            "additionalProperties": false
        """));
    }

    private static void RejectUnsupportedKeywords()
    {
        RejectSchema(Root("""
            "type": "object",
            "properties": { "value": { "type": "string", "pattern": "^a" } },
            "required": [ "value" ],
            "additionalProperties": false
        """));
        RejectSchema(Root("""
            "type": "object",
            "properties": { "value": { "type": "string", "minLength": 1 } },
            "required": [ "value" ],
            "additionalProperties": false
        """));
        RejectSchema(Root("""
            "type": "object",
            "properties": { "value": { "$ref": "#/$defs/value" } },
            "required": [ "value" ],
            "additionalProperties": false
        """));
        RejectSchema(Root("""
            "type": "object",
            "properties": { "value": { "type": "string" } },
            "required": [ "value" ],
            "additionalProperties": false,
            "oneOf": [ { "required": [ "value" ] } ]
        """));
    }

    private static void RejectInvalidOutputs()
    {
        RejectOutput(Root(ObjectMembers), null!);
        RejectOutput(Root(ObjectMembers), "{}");
        RejectOutput(Root(ObjectMembers), """{ "value": "ok", "other": 1 }""");
        RejectOutput(Root(ObjectMembers), """{ "value": 1 }""");
        RejectOutput(FullSchema, ValidOutput.Replace("\"status\": \"ready\"", "\"status\": \"unknown\"", StringComparison.Ordinal));
        RejectOutput(FullSchema, ValidOutput.Replace("\"score\": 1", "\"score\": -0.1", StringComparison.Ordinal));
        RejectOutput(FullSchema, ValidOutput.Replace("\"score\": 1", "\"score\": 1.1", StringComparison.Ordinal));
        RejectOutput(FullSchema, ValidOutput.Replace("\"score\": 1", "\"score\": \"0.5\"", StringComparison.Ordinal));
        RejectOutput(FullSchema, ValidOutput.Replace("\"count\": 2", "\"count\": 1.5", StringComparison.Ordinal));
        RejectOutput(FullSchema, ValidOutput.Replace("\"note\": null", "\"note\": 5", StringComparison.Ordinal));
        RejectOutput(FullSchema, ValidOutput.Replace("\"flag\": true", "\"flag\": \"true\"", StringComparison.Ordinal));
        RejectOutput(FullSchema, ValidOutput.Replace("\"tags\": [ \"a\" ]", "\"tags\": []", StringComparison.Ordinal));
        RejectOutput(FullSchema, ValidOutput.Replace("\"tags\": [ \"a\" ]", "\"tags\": [ \"a\", \"b\", \"c\" ]", StringComparison.Ordinal));
        RejectOutput(FullSchema, ValidOutput.Replace("\"tags\": [ \"a\" ]", "\"tags\": [ 1 ]", StringComparison.Ordinal));
        RejectOutput(FullSchema, ValidOutput.Replace("\"trust\": 0.5", "\"trust\": 2", StringComparison.Ordinal));
        RejectOutput(FullSchema, ValidOutput.Replace("\"trust\": 0.5", "\"trust\": \"high\"", StringComparison.Ordinal));
        RejectOutput(FullSchema, ValidOutput.Replace("\"op\": \"add\"", "\"op\": \"replace\"", StringComparison.Ordinal));
        RejectOutput(FullSchema, ValidOutput.Replace(
            "\"op\": \"add\",", "\"op\": \"add\", \"unexpected\": true,", StringComparison.Ordinal));
        RejectOutput(FullSchema, ValidOutput.Replace(", \"extra\": {}", "", StringComparison.Ordinal));
    }

    private static void RejectDuplicateAndMalformedJson()
    {
        RejectSchema("""
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "type": "object",
          "type": "object",
          "properties": { "value": { "type": "string" } },
          "required": [ "value" ],
          "additionalProperties": false
        }
        """);
        RejectSchema("""{ "type": "object", """);
        RejectOutput(Root(ObjectMembers), """{ "value": "a", "value": "b" }""");
        RejectOutput(Root(ObjectMembers), """{ "value": "a", }""");
        RejectOutput(Root(ObjectMembers), """{ "value": """);
    }

    private static void RejectInexactNumbers()
    {
        RejectSchema(Root("""
            "type": "object",
            "properties": {
              "value": { "type": "number", "maximum": 1.00000000000000000000000000000001 }
            },
            "required": [ "value" ],
            "additionalProperties": false
        """));
        RejectOutput(FullSchema, ValidOutput.Replace("\"score\": 1", "\"score\": 1.00000000000000000000000000000001", StringComparison.Ordinal));
        RejectOutput(FullSchema, ValidOutput.Replace("\"score\": 1", "\"score\": 1e-30", StringComparison.Ordinal));
        RejectOutput(FullSchema, ValidOutput.Replace("\"score\": 1", "\"score\": -1e-30", StringComparison.Ordinal));
        RejectOutput(FullSchema, ValidOutput.Replace("\"count\": 2", "\"count\": 1e400", StringComparison.Ordinal));
        RejectOutput(FullSchema, ValidOutput.Replace("\"count\": 2", "\"count\": 2.00000000000000000000000000000001", StringComparison.Ordinal));
    }

    private static string Root(string members) => $$"""
    {
      "$schema": "{{Draft}}",
    {{members}}
    }
    """;

    private static void Accept(string schema, string output)
    {
        try
        {
            OutputSchema.Validate(schema, output);
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidOperationException($"Expected acceptance but validation failed: {ex.Message}", ex);
        }
    }

    private static void RejectSchema(string schema, string output = "{}")
    {
        try
        {
            OutputSchema.Validate(schema, output);
        }
        catch (InvalidDataException ex) when (ex.Message == SchemaErrorMessage)
        {
            return;
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidOperationException($"Expected schema rejection but received: {ex.Message}", ex);
        }

        throw new InvalidOperationException("Expected schema rejection but validation succeeded.");
    }

    private static void RejectOutput(string schema, string output)
    {
        try
        {
            OutputSchema.Validate(schema, output);
        }
        catch (InvalidDataException ex) when (ex.Message == OutputErrorMessage)
        {
            return;
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidOperationException($"Expected output rejection but received: {ex.Message}", ex);
        }

        throw new InvalidOperationException("Expected output rejection but validation succeeded.");
    }
}
