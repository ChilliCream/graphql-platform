using System.Buffers;
using System.Text;
using System.Text.Json;
using HotChocolate.Buffers;
using HotChocolate.Text.Json;

namespace HotChocolate.Fusion.Text.Json;

public sealed class SourceResultDocumentTests
{
    [Fact]
    public void Parse_Should_NotThrow_When_DisposedAndInputBufferIsNotPooled()
    {
        var json = """
                   {
                     "id": 1
                   }
                   """u8.ToArray();

        var result = SourceResultDocument.Parse(CommonTestExtensions.CreateArena(), json, json.Length);
        var exception = Record.Exception(result.Dispose);

        Assert.Null(exception);
    }

    [Fact]
    public void TryGetProperty_String_Name()
    {
        var json = """
                   {
                     "user": {
                       "name": "John",
                       "age": 30
                     },
                     "items": [1, 2, 3]
                   }
                   """u8.ToArray();

        var chunk = new byte[128 * 1024];
        json.AsSpan().CopyTo(chunk);

        var result = SourceResultDocument.Parse(CommonTestExtensions.CreateArena(), [chunk], json.Length, 1);
        if (result.Root.TryGetProperty("user", out var user))
        {
            Assert.Equal(JsonValueKind.Object, user.ValueKind);

            if (user.TryGetProperty("name", out var name))
            {
                Assert.Equal("John", name.AssertString());
                return;
            }
        }

        Assert.Fail("We should not get here.");
    }

    [Fact]
    public void GetProperty_String_Name()
    {
        var json = """
                   {
                     "user": {
                       "name": "John",
                       "age": 30
                     },
                     "items": [1, 2, 3]
                   }
                   """u8.ToArray();

        var chunk = new byte[128 * 1024];
        json.AsSpan().CopyTo(chunk);

        var result = SourceResultDocument.Parse(CommonTestExtensions.CreateArena(), [chunk], json.Length, 1);
        var user = result.Root.GetProperty("user");
        Assert.Equal(JsonValueKind.Object, user.ValueKind);
    }

    [Fact]
    public void TryGetProperty_Span_Name()
    {
        var json = """
                   {
                     "user": {
                       "name": "John",
                       "age": 30
                     },
                     "items": [1, 2, 3]
                   }
                   """u8.ToArray();

        var chunk = new byte[128 * 1024];
        json.AsSpan().CopyTo(chunk);

        var result = SourceResultDocument.Parse(CommonTestExtensions.CreateArena(), [chunk], json.Length, 1);
        if (result.Root.TryGetProperty("user"u8, out var user))
        {
            Assert.Equal(JsonValueKind.Object, user.ValueKind);

            if (user.TryGetProperty("name"u8, out var name))
            {
                Assert.Equal("John", name.AssertString());
                return;
            }
        }

        Assert.Fail("We should not get here.");
    }

    [Fact]
    public void GetProperty_Span_Name()
    {
        var json = """
                   {
                     "user": {
                       "name": "John",
                       "age": 30
                     },
                     "items": [1, 2, 3]
                   }
                   """u8.ToArray();

        var chunk = new byte[128 * 1024];
        json.AsSpan().CopyTo(chunk);

        var result = SourceResultDocument.Parse(CommonTestExtensions.CreateArena(), [chunk], json.Length, 1);
        var user = result.Root.GetProperty("user"u8);
        Assert.Equal(JsonValueKind.Object, user.ValueKind);
    }

    [Fact]
    public void EnumerateProperty_Mixed_Values()
    {
        var json = """
                   {
                     "a": 1,
                     "b": "abc",
                     "c": [1, 2, 3],
                     "d": { "a": 1 }
                   }
                   """u8.ToArray();

        var chunk = new byte[128 * 1024];
        json.AsSpan().CopyTo(chunk);

        var result = SourceResultDocument.Parse(CommonTestExtensions.CreateArena(), [chunk], json.Length, 1);

        using var enumerator = result.Root.EnumerateObject().GetEnumerator();

        Assert.True(enumerator.MoveNext());
        Assert.Equal("a", enumerator.Current.Name);
        Assert.Equal(JsonValueKind.Number, enumerator.Current.Value.ValueKind);

        Assert.True(enumerator.MoveNext());
        Assert.Equal("b", enumerator.Current.Name);
        Assert.Equal(JsonValueKind.String, enumerator.Current.Value.ValueKind);

        Assert.True(enumerator.MoveNext());
        Assert.Equal("c", enumerator.Current.Name);
        Assert.Equal(JsonValueKind.Array, enumerator.Current.Value.ValueKind);

        Assert.True(enumerator.MoveNext());
        Assert.Equal("d", enumerator.Current.Name);
        Assert.Equal(JsonValueKind.Object, enumerator.Current.Value.ValueKind);

        Assert.False(enumerator.MoveNext());
    }

    [Fact]
    public void EnumerateProperty_Leafs()
    {
        var json = """
                   {
                     "a": 1,
                     "b": 2,
                     "c": 3,
                     "d": 4
                   }
                   """u8.ToArray();

        var chunk = new byte[128 * 1024];
        json.AsSpan().CopyTo(chunk);

        var result = SourceResultDocument.Parse(CommonTestExtensions.CreateArena(), [chunk], json.Length, 1);

        using var enumerator = result.Root.EnumerateObject().GetEnumerator();

        Assert.True(enumerator.MoveNext());
        Assert.Equal("a", enumerator.Current.Name);
        Assert.Equal(JsonValueKind.Number, enumerator.Current.Value.ValueKind);

        Assert.True(enumerator.MoveNext());
        Assert.Equal("b", enumerator.Current.Name);
        Assert.Equal(JsonValueKind.Number, enumerator.Current.Value.ValueKind);

        Assert.True(enumerator.MoveNext());
        Assert.Equal("c", enumerator.Current.Name);
        Assert.Equal(JsonValueKind.Number, enumerator.Current.Value.ValueKind);

        Assert.True(enumerator.MoveNext());
        Assert.Equal("d", enumerator.Current.Name);
        Assert.Equal(JsonValueKind.Number, enumerator.Current.Value.ValueKind);

        Assert.False(enumerator.MoveNext());
    }

    [Fact]
    public void EnumerateProperty_Objects()
    {
        var json = """
                   {
                     "a": { "a": 1 },
                     "b": { "a": 1 },
                     "c": { "a": 1 },
                     "d": { "a": 1 }
                   }
                   """u8.ToArray();

        var chunk = new byte[128 * 1024];
        json.AsSpan().CopyTo(chunk);

        var result = SourceResultDocument.Parse(CommonTestExtensions.CreateArena(), [chunk], json.Length, 1);

        using var enumerator = result.Root.EnumerateObject().GetEnumerator();

        Assert.True(enumerator.MoveNext());
        Assert.Equal("a", enumerator.Current.Name);
        Assert.Equal(JsonValueKind.Object, enumerator.Current.Value.ValueKind);

        Assert.True(enumerator.MoveNext());
        Assert.Equal("b", enumerator.Current.Name);
        Assert.Equal(JsonValueKind.Object, enumerator.Current.Value.ValueKind);

        Assert.True(enumerator.MoveNext());
        Assert.Equal("c", enumerator.Current.Name);
        Assert.Equal(JsonValueKind.Object, enumerator.Current.Value.ValueKind);

        Assert.True(enumerator.MoveNext());
        Assert.Equal("d", enumerator.Current.Name);
        Assert.Equal(JsonValueKind.Object, enumerator.Current.Value.ValueKind);

        Assert.False(enumerator.MoveNext());
    }

    [Fact]
    public void EnumerateArray_Leafs()
    {
        var json = """
                   {
                     "a": [1, 2, 3]
                   }
                   """u8.ToArray();

        var chunk = new byte[128 * 1024];
        json.AsSpan().CopyTo(chunk);

        var result = SourceResultDocument.Parse(CommonTestExtensions.CreateArena(), [chunk], json.Length, 1);
        var prop = result.Root.GetProperty("a");
        using var enumerator = prop.EnumerateArray().GetEnumerator();

        Assert.True(enumerator.MoveNext());
        Assert.Equal(1, enumerator.Current.GetInt32());

        Assert.True(enumerator.MoveNext());
        Assert.Equal(2, enumerator.Current.GetInt32());

        Assert.True(enumerator.MoveNext());
        Assert.Equal(3, enumerator.Current.GetInt32());

        Assert.False(enumerator.MoveNext());
    }

    [Fact]
    public void EnumerateArray_Objects()
    {
        var json = """
                   {
                     "a": [{ "a" : 1 }, { "a" : 1 }, { "a" : 1 }]
                   }
                   """u8.ToArray();

        var chunk = new byte[128 * 1024];
        json.AsSpan().CopyTo(chunk);

        var result = SourceResultDocument.Parse(CommonTestExtensions.CreateArena(), [chunk], json.Length, 1);
        var prop = result.Root.GetProperty("a");
        using var enumerator = prop.EnumerateArray().GetEnumerator();

        Assert.True(enumerator.MoveNext());
        Assert.Equal(JsonValueKind.Object, enumerator.Current.ValueKind);

        Assert.True(enumerator.MoveNext());
        Assert.Equal(JsonValueKind.Object, enumerator.Current.ValueKind);

        Assert.True(enumerator.MoveNext());
        Assert.Equal(JsonValueKind.Object, enumerator.Current.ValueKind);

        Assert.False(enumerator.MoveNext());
    }

    [Fact]
    public void Parse_CrossChunk_LongString_And_Array()
    {
        // Build a JSON payload that exceeds one 128 KiB chunk so it must span two chunks.
        const int chunkSize = 128 * 1024; // 131072
        const int blobChars = 130 * 1024; // 133120 > 1 chunk

        var sb = new StringBuilder();
        sb.Append("{\"a\":[1,2,3],\"blob\":\"");
        sb.Append('x', blobChars);
        sb.Append("\"}");

        var json = Encoding.UTF8.GetBytes(sb.ToString());
        Assert.True(json.Length > chunkSize);
        Assert.True(json.Length < 2 * chunkSize); // keep it inside two chunks for the test

        var chunk1 = new byte[chunkSize];
        var chunk2 = new byte[chunkSize];

        json.AsSpan(0, chunkSize).CopyTo(chunk1);
        json.AsSpan(chunkSize).CopyTo(chunk2);

        var result = SourceResultDocument.Parse(
            CommonTestExtensions.CreateArena(),
            [chunk1, chunk2],
            json.Length - chunkSize,
            2);

        // Assert small array parses and enumerates correctly.
        var a = result.Root.GetProperty("a");
        using var e = a.EnumerateArray().GetEnumerator();
        Assert.True(e.MoveNext());
        Assert.Equal(1, e.Current.GetInt32());
        Assert.True(e.MoveNext());
        Assert.Equal(2, e.Current.GetInt32());
        Assert.True(e.MoveNext());
        Assert.Equal(3, e.Current.GetInt32());
        Assert.False(e.MoveNext());

        // Assert the large string crosses the boundary intact.
        var blob = result.Root.GetProperty("blob").AssertString();
        Assert.Equal(blobChars, blob.Length);
        Assert.Equal('x', blob[0]);
        Assert.Equal('x', blob[^1]);
    }

    [Fact]
    public void Parse_CrossChunk_LongEscapedString()
    {
        // Build a long string (> 1 chunk) that contains escape sequences
        const int chunkSize = 128 * 1024; // 131072
        const int baseLen = 130 * 1024; // 133120 > 1 chunk

        var sb = new StringBuilder();
        sb.Append("{\"blob\":\"");

        // Insert escapes approximately every ~1024 chars
        var remaining = baseLen;
        var block = new string('x', 1016);
        while (remaining > 0)
        {
            var take = Math.Min(1016, remaining);
            sb.Append(block.AsSpan(0, take));
            remaining -= take;
            if (remaining > 0)
            {
                // add a mix of escapes so unescape path is exercised
                sb.Append("\\n");       // newline
                sb.Append("\\t");       // tab
                sb.Append("\\u0041");  // 'A'
            }
        }

        sb.Append("\"}");

        var json = Encoding.UTF8.GetBytes(sb.ToString());
        Assert.True(json.Length > chunkSize); // ensure cross-chunk

        var chunk1 = new byte[chunkSize];
        var chunk2 = new byte[chunkSize];
        json.AsSpan(0, chunkSize).CopyTo(chunk1);
        json.AsSpan(chunkSize).CopyTo(chunk2);

        // last arg is bytes used in the last chunk
        var result = SourceResultDocument.Parse(
            CommonTestExtensions.CreateArena(),
            [chunk1, chunk2],
            json.Length - chunkSize,
            2);

        // Compare against System.Text.Json to validate unescape correctness
        using var stj = JsonDocument.Parse(json);
        var expected = stj.RootElement.GetProperty("blob").GetString();
        var actual = result.Root.GetProperty("blob").AssertString();

        Assert.Equal(expected, actual);
        Assert.Contains('\n', actual);
        Assert.Contains('\t', actual);
        Assert.Contains('A', actual); // from \u0041
    }

    [Fact]
    public void EnumerateArray_Objects_CrossChunk_Many()
    {
        const int chunkSize = 128 * 1024;
        const int elements = 500_000;

        var sb = new StringBuilder();
        sb.Append("{\"a\":[");
        for (var i = 0; i < elements; i++)
        {
            if (i > 0)
            {
                sb.Append(',');
            }
            sb.Append("{\"v\":1}");
        }
        sb.Append("]}");

        var json = Encoding.UTF8.GetBytes(sb.ToString());

        // Calculate number of chunks needed
        var chunkCount = (json.Length + chunkSize - 1) / chunkSize;
        var chunks = new byte[chunkCount][];

        // Generate chunks dynamically, each exactly 128KB
        for (var i = 0; i < chunkCount; i++)
        {
            chunks[i] = new byte[chunkSize];
            var sourceOffset = i * chunkSize;
            var bytesToCopy = Math.Min(chunkSize, json.Length - sourceOffset);

            if (bytesToCopy > 0)
            {
                json.AsSpan(sourceOffset, bytesToCopy).CopyTo(chunks[i]);
            }
            // Remaining bytes in chunk are already zero-initialized
        }

        // Calculate actual data length in the last chunk
        var lastChunkDataLength = json.Length % chunkSize;
        if (lastChunkDataLength == 0 && chunkCount > 0)
        {
            lastChunkDataLength = chunkSize;
        }

        var result = SourceResultDocument.Parse(
            CommonTestExtensions.CreateArena(),
            chunks,
            lastChunkDataLength,
            chunkCount);
        var prop = result.Root.GetProperty("a");

        var count = 0;
        foreach (var el in prop.EnumerateArray())
        {
            Assert.Equal(JsonValueKind.Object, el.ValueKind);
            Assert.Equal(1, el.GetProperty("v").GetInt32());
            count++;
        }

        Assert.Equal(elements, count);
    }

    [Fact]
    public void Parse_EmptyObject_Success()
    {
        var json = "{}"u8.ToArray();
        var chunk = new byte[128 * 1024];
        json.AsSpan().CopyTo(chunk);

        var result = SourceResultDocument.Parse(CommonTestExtensions.CreateArena(), [chunk], json.Length, 1);
        Assert.Equal(JsonValueKind.Object, result.Root.ValueKind);
        Assert.Equal(0, result.Root.GetPropertyCount());
    }

    [Fact]
    public void Parse_EmptyArray_Success()
    {
        var json = "{\"arr\": []}"u8.ToArray();
        var chunk = new byte[128 * 1024];
        json.AsSpan().CopyTo(chunk);

        var result = SourceResultDocument.Parse(CommonTestExtensions.CreateArena(), [chunk], json.Length, 1);
        var arr = result.Root.GetProperty("arr");
        Assert.Equal(0, arr.GetArrayLength());
    }

    [Fact]
    public void GetProperty_NonExistent_ThrowsKeyNotFoundException()
    {
        var json = "{\"a\": 1}"u8.ToArray();
        var chunk = new byte[128 * 1024];
        json.AsSpan().CopyTo(chunk);

        var result = SourceResultDocument.Parse(CommonTestExtensions.CreateArena(), [chunk], json.Length, 1);
        Assert.Throws<KeyNotFoundException>(() => result.Root.GetProperty("nonexistent"));
    }

    [Fact]
    public void ArrayAccess_OutOfBounds_ThrowsIndexOutOfRange()
    {
        var json = "{\"arr\": [1, 2, 3]}"u8.ToArray();
        var chunk = new byte[128 * 1024];
        json.AsSpan().CopyTo(chunk);

        var result = SourceResultDocument.Parse(CommonTestExtensions.CreateArena(), [chunk], json.Length, 1);
        var arr = result.Root.GetProperty("arr");
        Assert.Throws<IndexOutOfRangeException>(() => arr[5]);
    }

    [Fact]
    public void Parse_AllNumericTypes_Success()
    {
        var json = """
        {
            "sbyte": -128,
            "byte": 255,
            "short": -32768,
            "ushort": 65535,
            "int": -2147483648,
            "uint": 4294967295,
            "long": -9223372036854775808,
            "ulong": 18446744073709551615,
            "float": 3.14,
            "double": 3.141592653589793,
            "decimal": 79228162514264337593543950335,
            "scientific": 1.23e10
        }
        """u8.ToArray();

        var chunk = new byte[128 * 1024];
        json.AsSpan().CopyTo(chunk);

        var result = SourceResultDocument.Parse(CommonTestExtensions.CreateArena(), [chunk], json.Length, 1);

        Assert.True(result.Root.GetProperty("sbyte").TryGetSByte(out var sb));
        Assert.Equal(-128, sb);

        Assert.True(result.Root.GetProperty("byte").TryGetByte(out var b));
        Assert.Equal(255, b);

        Assert.True(result.Root.GetProperty("scientific").TryGetDouble(out var sci));
        Assert.Equal(1.23e10, sci);
    }

    [Fact]
    public void Parse_InvalidNumericConversion_ReturnsFalse()
    {
        var json = "{\"big\": 999999999999999999999999}"u8.ToArray();
        var chunk = new byte[128 * 1024];
        json.AsSpan().CopyTo(chunk);

        var result = SourceResultDocument.Parse(CommonTestExtensions.CreateArena(), [chunk], json.Length, 1);
        Assert.False(result.Root.GetProperty("big").TryGetInt32(out _));
    }

    [Fact]
    public void Parse_EscapedStrings_UnescapesCorrectly()
    {
        var json = """
        {
            "newline": "line1\nline2",
            "tab": "col1\tcol2",
            "quote": "say \"hello\"",
            "backslash": "path\\to\\file",
            "unicode": "\u0041\u0042\u0043"
        }
        """u8.ToArray();

        var chunk = new byte[128 * 1024];
        json.AsSpan().CopyTo(chunk);

        var result = SourceResultDocument.Parse(CommonTestExtensions.CreateArena(), [chunk], json.Length, 1);

        Assert.Equal("line1\nline2", result.Root.GetProperty("newline").GetString());
        Assert.Equal("say \"hello\"", result.Root.GetProperty("quote").GetString());
        Assert.Equal("ABC", result.Root.GetProperty("unicode").GetString());
    }

    [Fact]
    public void ValueEquals_WithEscapedStrings_WorksCorrectly()
    {
        var json = "{\"escaped\": \"hello\\nworld\"}"u8.ToArray();
        var chunk = new byte[128 * 1024];
        json.AsSpan().CopyTo(chunk);

        var result = SourceResultDocument.Parse(CommonTestExtensions.CreateArena(), [chunk], json.Length, 1);
        var prop = result.Root.GetProperty("escaped");

        Assert.True(prop.ValueEquals("hello\nworld"));
        Assert.False(prop.ValueEquals("hello\\nworld"));
    }

    [Fact]
    public void AssertUtf8String_Should_ReturnRawUtf8_When_StringIsNotEscaped()
    {
        // arrange
        var json = "{\"__typename\":\"Product\"}"u8.ToArray();
        using var result = SourceResultDocument.Parse(
            CommonTestExtensions.CreateArena(),
            json,
            json.Length);

        // act
        var typeName = result.Root.GetProperty("__typename").AssertUtf8String();

        // assert
        Assert.True(typeName.SequenceEqual("Product"u8));
    }

    [Fact]
    public void AssertUtf8String_Should_ReturnRawEscapedBytes_When_StringIsEscaped()
    {
        // arrange
        var json = "{\"__typename\":\"Pro\\u0064uct\"}"u8.ToArray();
        using var result = SourceResultDocument.Parse(
            CommonTestExtensions.CreateArena(),
            json,
            json.Length);

        // act
        var typeName = result.Root.GetProperty("__typename").AssertUtf8String();

        // assert
        // Escape sequences are not decoded; the raw bytes as stored are returned.
        Assert.True(typeName.SequenceEqual("Pro\\u0064uct"u8));
    }

    [Fact]
    public void AssertUtf8String_Should_Throw_When_ValueIsNotString()
    {
        // arrange
        var json = "{\"__typename\":42}"u8.ToArray();
        using var result = SourceResultDocument.Parse(
            CommonTestExtensions.CreateArena(),
            json,
            json.Length);
        var property = result.Root.GetProperty("__typename");

        // act
        void Act() => property.AssertUtf8String();

        // assert
        Assert.Throws<InvalidOperationException>(Act);
    }

    [Fact]
    public void AssertUtf8String_Should_Throw_When_ElementIsDefault()
    {
        // arrange
        var element = default(SourceResultElement);

        // act
        void Act() => element.AssertUtf8String();

        // assert
        Assert.Throws<InvalidOperationException>(Act);
    }

    [Fact]
    public void AssertUtf8String_Should_ReturnCorrectBytes_When_StringSpansChunks()
    {
        // arrange
        var json = Encoding.UTF8.GetBytes(
            $"{{\"padding\":\"{new string('x', 993)}\",\"__typename\":\"Product\"}}");
        var chunks = new[]
        {
            json[..1024],
            json[1024..]
        };
        using var result = SourceResultDocument.Parse(
            CommonTestExtensions.CreateArena(),
            chunks,
            chunks[1].Length,
            chunks.Length);

        // act
        var typeName = result.Root.GetProperty("__typename").AssertUtf8String();

        // assert
        Assert.True(typeName.SequenceEqual("Product"u8));
    }

    [Fact]
    public void TryGetProperty_EscapedPropertyNames_WorksCorrectly()
    {
        var json = "{\"prop\\nname\": 42}"u8.ToArray();
        var chunk = new byte[128 * 1024];
        json.AsSpan().CopyTo(chunk);

        var result = SourceResultDocument.Parse(CommonTestExtensions.CreateArena(), [chunk], json.Length, 1);

        Assert.True(result.Root.TryGetProperty("prop\nname", out var value));
        Assert.Equal(42, value.GetInt32());
    }

    [Fact]
    public void TryGetProperty_DuplicatePropertyNames_ReturnsLast()
    {
        var json = "{\"key\": 1, \"key\": 2, \"key\": 3}"u8.ToArray();
        var chunk = new byte[128 * 1024];
        json.AsSpan().CopyTo(chunk);

        var result = SourceResultDocument.Parse(CommonTestExtensions.CreateArena(), [chunk], json.Length, 1);
        Assert.Equal(3, result.Root.GetProperty("key").GetInt32());
    }

    [Fact]
    public void Parse_DeeplyNestedStructure_Success()
    {
        var json = """
        {
            "level1": {
                "level2": {
                    "level3": {
                        "level4": {
                            "value": "deep"
                        }
                    }
                }
            }
        }
        """u8.ToArray();

        var chunk = new byte[128 * 1024];
        json.AsSpan().CopyTo(chunk);

        var result = SourceResultDocument.Parse(CommonTestExtensions.CreateArena(), [chunk], json.Length, 1);
        var deep = result.Root
            .GetProperty("level1")
            .GetProperty("level2")
            .GetProperty("level3")
            .GetProperty("level4")
            .GetProperty("value");

        Assert.Equal("deep", deep.GetString());
    }

    [Fact]
    public void Parse_NestedArraysAndObjects_Success()
    {
        var json = """
        {
            "matrix": [
                [1, 2, 3],
                [4, 5, 6]
            ],
            "users": [
                {"name": "Alice", "scores": [95, 87]},
                {"name": "Bob", "scores": [82, 91]}
            ]
        }
        """u8.ToArray();

        var chunk = new byte[128 * 1024];
        json.AsSpan().CopyTo(chunk);

        var result = SourceResultDocument.Parse(CommonTestExtensions.CreateArena(), [chunk], json.Length, 1);
        var firstUser = result.Root.GetProperty("users")[0];
        Assert.Equal("Alice", firstUser.GetProperty("name").GetString());
        Assert.Equal(95, firstUser.GetProperty("scores")[0].GetInt32());
    }

    [Fact]
    public void Dispose_MultipleTimes_DoesNotThrow()
    {
        var json = "{\"a\": 1}"u8.ToArray();
        var chunk = new byte[128 * 1024];
        json.AsSpan().CopyTo(chunk);

        var result = SourceResultDocument.Parse(CommonTestExtensions.CreateArena(), [chunk], json.Length, 1);
        result.Dispose();
        result.Dispose(); // Should not throw
    }

    [Fact]
    public void Access_AfterDispose_ThrowsObjectDisposedException()
    {
        var json = "{\"a\": 1}"u8.ToArray();
        var chunk = new byte[128 * 1024];
        json.AsSpan().CopyTo(chunk);

        var result = SourceResultDocument.Parse(CommonTestExtensions.CreateArena(), [chunk], json.Length, 1);
        result.Dispose();

        Assert.Throws<ObjectDisposedException>(() => result.Root.GetProperty("a"));
    }

    [Fact]
    public void Parse_BooleanAndNullValues_Success()
    {
        var json = """
        {
            "isTrue": true,
            "isFalse": false,
            "isNull": null
        }
        """u8.ToArray();

        var chunk = new byte[128 * 1024];
        json.AsSpan().CopyTo(chunk);

        var result = SourceResultDocument.Parse(CommonTestExtensions.CreateArena(), [chunk], json.Length, 1);

        Assert.True(result.Root.GetProperty("isTrue").GetBoolean());
        Assert.False(result.Root.GetProperty("isFalse").GetBoolean());
        Assert.Null(result.Root.GetProperty("isNull").GetString());
    }

    [Fact]
    public void ValueEquals_WithStrings_WorksCorrectly()
    {
        var json = "{\"str\": \"test value\"}"u8.ToArray();
        var chunk = new byte[128 * 1024];
        json.AsSpan().CopyTo(chunk);

        var result = SourceResultDocument.Parse(CommonTestExtensions.CreateArena(), [chunk], json.Length, 1);
        var prop = result.Root.GetProperty("str");

        Assert.True(prop.ValueEquals("test value"));
        Assert.False(prop.ValueEquals("different value"));
        Assert.True(prop.ValueEquals("test value"u8));
        Assert.False(prop.ValueEquals("different value"u8));
    }

    [Fact]
    public void ValueEquals_WithNull_WorksCorrectly()
    {
        var json = "{\"null\": null, \"str\": \"notNull\"}"u8.ToArray();
        var chunk = new byte[128 * 1024];
        json.AsSpan().CopyTo(chunk);

        var result = SourceResultDocument.Parse(CommonTestExtensions.CreateArena(), [chunk], json.Length, 1);

        Assert.True(result.Root.GetProperty("null").ValueEquals((string?)null));
        Assert.False(result.Root.GetProperty("str").ValueEquals((string?)null));
    }

    [Fact]
    public void ArrayAccess_ByIndex_WorksCorrectly()
    {
        var json = "{\"arr\": [\"zero\", \"one\", \"two\"]}"u8.ToArray();
        var chunk = new byte[128 * 1024];
        json.AsSpan().CopyTo(chunk);

        var result = SourceResultDocument.Parse(CommonTestExtensions.CreateArena(), [chunk], json.Length, 1);
        var arr = result.Root.GetProperty("arr");

        Assert.Equal("zero", arr[0].GetString());
        Assert.Equal("one", arr[1].GetString());
        Assert.Equal("two", arr[2].GetString());
        Assert.Equal(3, arr.GetArrayLength());
    }

    [Fact]
    public void EnumerateObject_PropertyNameEquals_WorksCorrectly()
    {
        var json = """
        {
            "name": "Alice",
            "age": 30,
            "city": "NYC"
        }
        """u8.ToArray();

        var chunk = new byte[128 * 1024];
        json.AsSpan().CopyTo(chunk);

        var result = SourceResultDocument.Parse(CommonTestExtensions.CreateArena(), [chunk], json.Length, 1);

        var foundNames = new List<string>();
        foreach (var property in result.Root.EnumerateObject())
        {
            foundNames.Add(property.Name);

            if (property.NameEquals("name"))
            {
                Assert.Equal("Alice", property.Value.GetString());
            }
            else if (property.NameEquals("age"))
            {
                Assert.Equal(30, property.Value.GetInt32());
            }
        }

        Assert.Equal(["name", "age", "city"], foundNames);
    }

    [Fact]
    public void GetRawText_ReturnsOriginalJson_Success()
    {
        var json = """
        {
            "number": 42,
            "string": "hello",
            "object": {"nested": true}
        }
        """u8.ToArray();

        var chunk = new byte[128 * 1024];
        json.AsSpan().CopyTo(chunk);

        var result = SourceResultDocument.Parse(CommonTestExtensions.CreateArena(), [chunk], json.Length, 1);

        Assert.Equal("42", result.Root.GetProperty("number").GetRawText());
        Assert.Equal("\"hello\"", result.Root.GetProperty("string").GetRawText());
        Assert.Contains("nested", result.Root.GetProperty("object").GetRawText());
    }

    [Fact]
    public void GetRawText_Array_Success()
    {
        var json = "{\"arr\":[1,2,3],\"next\":4}"u8.ToArray();
        var chunk = new byte[128 * 1024];
        json.AsSpan().CopyTo(chunk);

        var result = SourceResultDocument.Parse(CommonTestExtensions.CreateArena(), [chunk], json.Length, 1);

        var array = result.Root.GetProperty("arr");
        Assert.Equal("[1,2,3]", array.GetRawText());
        Assert.Equal("[1,2,3]", Encoding.UTF8.GetString(array.GetRawValueAsMemory().Span));
    }

    [Fact]
    public void RawJsonFormatter_Should_PreservePropertyNames_When_SourceNamesContainEscapes()
    {
        var json =
            """
            {
              "ascii": 1,
              "quote\"name": 2,
              "backslash\\name": 3,
              "newline\nname": 4
            }
            """u8.ToArray();
        using var arena = new MemoryArena();
        using var document = SourceResultDocument.Parse(arena, json, json.Length);
        var output = new ArrayBufferWriter<byte>();
        var writer = new JsonWriter(output, new JsonWriterOptions());
        var formatter = new SourceResultDocument.RawJsonFormatter(document, writer);

        formatter.WriteValue(default);

        var serialized = Encoding.UTF8.GetString(output.WrittenSpan);
        Assert.Equal(
            """{"ascii":1,"quote\"name":2,"backslash\\name":3,"newline\nname":4}""",
            serialized);

        using var emitted = JsonDocument.Parse(output.WrittenMemory);
        var actual = emitted.RootElement
            .EnumerateObject()
            .Select(static property => (property.Name, property.Value.GetInt32()))
            .ToArray();
        var expected = new[]
        {
            ("ascii", 1),
            ("quote\"name", 2),
            ("backslash\\name", 3),
            ("newline\nname", 4)
        };

        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RawJsonFormatter_Should_WriteCrossChunkScalars_When_ValuesStraddleChunkBoundaries(
        bool indented)
    {
        var escapedString = new string('a', 1018) + "\\nxx";
        var padding = new string('b', 2037);
        const string number = "1234567890";
        var json = Encoding.UTF8.GetBytes($"[0,\"{escapedString}\",\"{padding}\",{number},1]");
        const int stringStart = 3;
        var stringEnd = stringStart + Encoding.UTF8.GetByteCount(escapedString) + 2;
        var numberStart = stringEnd + Encoding.UTF8.GetByteCount(padding) + 4;
        var numberEnd = numberStart + number.Length;
        var firstChunkEnd = SourceResultDocument.GetDataChunkSize(0);
        var secondChunkEnd = firstChunkEnd + SourceResultDocument.GetDataChunkSize(1);

        Assert.True(stringStart < firstChunkEnd && firstChunkEnd < stringEnd);
        Assert.True(numberStart < secondChunkEnd && secondChunkEnd < numberEnd);

        using var arena = new MemoryArena();
        using var input = new ArenaBufferWriter(arena);
        var inputSpan = input.GetSpan(json.Length);
        json.CopyTo(inputSpan);
        input.Advance(json.Length);
        using var document = SourceResultDocument.ParseFilled(
            arena,
            input.Segments,
            input.UsedChunks,
            input.LastLength);
        var output = new ArrayBufferWriter<byte>();
        var writer = new JsonWriter(output, new JsonWriterOptions { Indented = indented });
        var formatter = new SourceResultDocument.RawJsonFormatter(document, writer);

        formatter.WriteValue(default);

        var expected = indented
            ? $"[\n  0,\n  \"{escapedString}\",\n  \"{padding}\",\n  {number},\n  1\n]"
            : Encoding.UTF8.GetString(json);
        Assert.Equal(expected, Encoding.UTF8.GetString(output.WrittenSpan));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WriteRawValueTo_Should_ValidateBeforeWriting_When_ValueIsTooLarge(bool isString)
    {
        using var document = SourceResultDocument.Parse(
            CommonTestExtensions.CreateArena(),
            "0"u8.ToArray(),
            1);
        var output = new ArrayBufferWriter<byte>();
        var writer = new JsonWriter(output, new JsonWriterOptions());

        var exception = Assert.Throws<ArgumentException>(() =>
        {
            if (isString)
            {
                document.WriteRawStringValueTo(writer, location: 0, size: 166_666_667);
            }
            else
            {
                document.WriteRawNumberValueTo(writer, location: 0, size: 166_666_667);
            }
        });

        Assert.Equal(
            "The JSON value of length 166666667 is too large and not supported. (Parameter 'value')",
            exception.Message);
        Assert.Equal("value", exception.ParamName);
        Assert.Equal(0, output.WrittenCount);
    }

    [Fact]
    public void ReadRawValue_Should_ReturnValue_When_ValueEndsAtChunkEnd()
    {
        // arrange
        // The first chunk of the document holds 1024 bytes.
        using var document = ParseWithValueAt(1017, "1234567");
        var row = document.Root.GetProperty("value").GetValueRow();

        // act
        var value = document.ReadRawValue(row.Location, row.SizeOrLength);

        // assert
        Assert.Equal("1234567", Encoding.UTF8.GetString(value));
    }

    [Fact]
    public void ReadRawValue_Should_CopyValue_When_ValueSpansChunks()
    {
        // arrange
        // The first chunk of the document holds 1024 bytes.
        using var document = ParseWithValueAt(1020, "1234567");
        var row = document.Root.GetProperty("value").GetValueRow();

        // act
        var value = document.ReadRawValue(row.Location, row.SizeOrLength);

        // assert
        Assert.Equal("1234567", Encoding.UTF8.GetString(value));
    }

    [Fact]
    public void WriteRawValueTo_Should_CopySourceBytes_When_ObjectHasWhiteSpaceAndEscapes()
    {
        // arrange
        var json =
            """
            {"value": { "a" : [ 1 , null , "x\u00e9\/" ] ,
             "b\u0041" : null , "n" : 1.0E+2 } }
            """u8.ToArray();
        using var document = SourceResultDocument.Parse(
            CommonTestExtensions.CreateArena(),
            json,
            json.Length);
        var output = new ArrayBufferWriter<byte>();
        var writer = new JsonWriter(output, new JsonWriterOptions());

        // act
        document.Root.GetProperty("value").WriteRawValueTo(writer);

        // assert
        Assert.Equal(
            """
            { "a" : [ 1 , null , "x\u00e9\/" ] ,
             "b\u0041" : null , "n" : 1.0E+2 }
            """,
            Encoding.UTF8.GetString(output.WrittenSpan));
    }

    [Fact]
    public void WriteRawValueTo_Should_WriteSeparators_When_ValueIsPropertyValueAndLaterArrayItem()
    {
        // arrange
        var json = """{"value": [ true , "a" ]}"""u8.ToArray();
        using var document = SourceResultDocument.Parse(
            CommonTestExtensions.CreateArena(),
            json,
            json.Length);
        var value = document.Root.GetProperty("value");
        var output = new ArrayBufferWriter<byte>();
        var writer = new JsonWriter(output, new JsonWriterOptions());

        // act
        writer.WriteStartObject();
        writer.WritePropertyName("first"u8);
        value.WriteRawValueTo(writer);
        writer.WritePropertyName("list"u8);
        writer.WriteStartArray();
        writer.WriteNumberValue(1);
        value.WriteRawValueTo(writer);
        writer.WriteNullValue();
        writer.WriteEndArray();
        writer.WritePropertyName("last"u8);
        writer.WriteBooleanValue(false);
        writer.WriteEndObject();

        // assert
        Assert.Equal(
            """{"first":[ true , "a" ],"list":[1,[ true , "a" ],null],"last":false}""",
            Encoding.UTF8.GetString(output.WrittenSpan));
    }

    [Theory]
    [InlineData("\"a\\\"b\\u00e9\\/\"")]
    [InlineData("1.0e2")]
    [InlineData("-0.50E-3")]
    [InlineData("true")]
    [InlineData("false")]
    [InlineData("null")]
    public void WriteRawValueTo_Should_CopySourceSpelling_When_ValueIsScalar(string value)
    {
        // arrange
        var json = Encoding.UTF8.GetBytes("{\"value\": " + value + " }");
        using var document = SourceResultDocument.Parse(
            CommonTestExtensions.CreateArena(),
            json,
            json.Length);
        var element = document.Root.GetProperty("value");
        var output = new ArrayBufferWriter<byte>();
        var writer = new JsonWriter(output, new JsonWriterOptions());

        // act
        writer.WriteStartArray();
        element.WriteRawValueTo(writer);
        element.WriteRawValueTo(writer);
        writer.WriteEndArray();

        // assert
        Assert.Equal($"[{value},{value}]", Encoding.UTF8.GetString(output.WrittenSpan));
    }

    [Theory]
    [InlineData("{ \"a\" : [ 1 , \"b\\u0041\" ] ,\n \"c\" : null }")]
    [InlineData("[ \"x\\/y\" , 2.50 , { } ]")]
    [InlineData("\"abc\\u00e9 def\\n ghi\"")]
    public void WriteRawValueTo_Should_CopySourceBytes_When_ValueSpansChunks(string value)
    {
        // arrange
        // The first chunk of the document holds 1024 bytes.
        const int valueStart = 1010;
        var chunkEnd = SourceResultDocument.GetDataChunkSize(0);
        var valueEnd = valueStart + Encoding.UTF8.GetByteCount(value);
        using var document = ParseWithValueAt(valueStart, value);
        var output = new ArrayBufferWriter<byte>();
        var writer = new JsonWriter(output, new JsonWriterOptions());

        // act
        writer.WriteStartArray();
        writer.WriteNumberValue(1);
        document.Root.GetProperty("value").WriteRawValueTo(writer);
        writer.WriteEndArray();

        // assert
        Assert.True(valueStart < chunkEnd && chunkEnd < valueEnd);
        Assert.Equal($"[1,{value}]", Encoding.UTF8.GetString(output.WrittenSpan));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[ null ]")]
    public void WriteRawValueTo_Should_WriteNull_When_WriterIgnoresNulls(string value)
    {
        // arrange
        var json = Encoding.UTF8.GetBytes("{\"value\": " + value + " }");
        using var document = SourceResultDocument.Parse(
            CommonTestExtensions.CreateArena(),
            json,
            json.Length);
        var element = document.Root.GetProperty("value");
        var output = new ArrayBufferWriter<byte>();
        var writer = new JsonWriter(
            output,
            new JsonWriterOptions(),
            JsonNullIgnoreCondition.Fields | JsonNullIgnoreCondition.Lists);

        // act
        writer.WriteStartObject();
        writer.WritePropertyName("a"u8);
        element.WriteRawValueTo(writer);
        writer.WritePropertyName("b"u8);
        writer.WriteStartArray();
        element.WriteRawValueTo(writer);
        writer.WriteEndArray();
        writer.WriteEndObject();

        // assert
        Assert.Equal(
            "{\"a\":" + value + ",\"b\":[" + value + "]}",
            Encoding.UTF8.GetString(output.WrittenSpan));
    }

    // Parses a document into the geometric chunks of an arena with the number property value
    // whose bytes start at valueStart.
    private static SourceResultDocument ParseWithValueAt(int valueStart, string value)
    {
        const string prefix = "{\"padding\":\"";
        const string separator = "\",\"value\":";
        var padding = new string('x', valueStart - prefix.Length - separator.Length);
        var json = Encoding.UTF8.GetBytes(prefix + padding + separator + value + ",\"tail\":\"xxxxxxxx\"}");
        return SourceResultDocument.Parse(CommonTestExtensions.CreateArena(), new ReadOnlySequence<byte>(json));
    }
}
