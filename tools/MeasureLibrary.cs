#:project ../src/NovelEpub.Library/NovelEpub.Library.csproj
#:property PublishAot=false

using System.Diagnostics;
using Microsoft.Data.Sqlite;
using NovelEpub.Core.Epub;
using NovelEpub.Core.Models;
using NovelEpub.Library;

if (args.Length is < 2 or > 3 || args[0] is not ("catalog" or "library" or "core"))
{
    Console.Error.WriteLine("Usage: MeasureLibrary catalog <new-folder> | (library|core) <input.txt> <new-folder>");
    return 2;
}

string mode = args[0];
string workspace = Path.GetFullPath(args[^1]);
if (Directory.Exists(workspace))
    throw new IOException("Choose a new measurement folder.");
Directory.CreateDirectory(workspace);
var options = new ConversionOptions();
var profile = new LibraryProfile(options);
using var process = Process.GetCurrentProcess();
long initialWorkingSet = process.WorkingSet64;
var time = Stopwatch.StartNew();

if (mode == "catalog")
{
    string root = Path.Combine(workspace, "Library");
    string path = Path.Combine(root, BookLibrary.DatabaseFileName);
    using (var prepared = new BookLibrary(root))
    using (var db = new SqliteConnection($"Data Source={prepared.DatabasePath};Foreign Keys=True;Pooling=False"))
    {
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            WITH RECURSIVE sequence(i) AS (
                SELECT 1 UNION ALL SELECT i+1 FROM sequence WHERE i<10000
            )
            INSERT INTO books(id,title,author,series,language,file_stem,created_utc,updated_utc)
            SELECT printf('%032x', i),'가상 도서 '||printf('%05d',i),'저자 '||i%45,'시리즈 '||i%200,'ko',
                'source-'||i,'2026-12-08T00:00:00Z','2026-12-08T00:00:00Z' FROM sequence;
            INSERT INTO sources(id,book_id,source_sha256,byte_length,created_utc)
                SELECT 's'||id,id,id||id,1000,'2026-12-08T00:00:00Z' FROM books;
            UPDATE books SET current_source_id='s'||id;
            INSERT INTO source_locations(id,source_id,storage_kind,path,path_key,byte_length,last_write_ticks,last_verified_utc)
                SELECT 'l'||id,id,0,'sample-'||id,'sample-'||id,1000,0,'2026-12-08T00:00:00Z' FROM sources;
            INSERT INTO tags(id,name,normalized_name) VALUES(1,'무협','무협');
            INSERT INTO book_tags(book_id,tag_id) SELECT id,1 FROM books WHERE title LIKE '%00';
            """;
        command.ExecuteNonQuery();
    }
    time.Restart();
    using var library = new BookLibrary(root);
    var facets = library.Facets(profile);
    var first = library.Search(profile);
    long startupMs = time.ElapsedMilliseconds;
    time.Restart();
    var page = library.Search(profile, "가상 도서", BookFilter.Unconverted, tag: "무협",
        sort: BookSort.Author, descending: true, offset: 20, limit: 25);
    if (first.Count != 10000 || facets.Counts[BookFilter.Unconverted] != 10000 || page.Count != 100 || page.Rows.Count != 25)
        throw new InvalidDataException("Unexpected catalog results.");
    long queryMs = time.ElapsedMilliseconds;
    process.Refresh();
    Console.WriteLine($"catalog={first.Count} openAndFirstPageMs={startupMs} filteredPageMs={queryMs} " +
        $"dbBytes={new FileInfo(path).Length} initialWorkingSet={initialWorkingSet} workingSet={process.WorkingSet64}");
    return 0;
}

string input = args[1];
string output;
long registration = 0;
if (mode == "library")
{
    using var library = new BookLibrary(Path.Combine(workspace, "Library"));
    time.Restart();
    var book = await library.ImportTextAsync(input);
    registration = time.ElapsedMilliseconds;
    time.Restart();
    var result = await library.ConvertAsync(book.BookId, profile);
    if (result.State != "succeeded")
        throw new InvalidDataException(result.Message);
    output = library.Resolve(library.GetBook(book.BookId).Editions.Single());
    if (library.Search(profile).Rows.Single().Status != BookStatus.Complete)
        throw new InvalidDataException("Unexpected conversion status.");
}
else
{
    time.Restart();
    var result = await new EpubConverter().ConvertAsync(new(input, workspace, options));
    output = result.OutputPath ?? throw new InvalidDataException(result.Error);
}
long conversion = time.ElapsedMilliseconds;
process.Refresh();
Console.WriteLine($"{mode} input={new FileInfo(input).Length} output={new FileInfo(output).Length} " +
    $"registrationMs={registration} conversionMs={conversion} peakWorkingSet={process.PeakWorkingSet64}");
Console.WriteLine(output);
return 0;
