using Microsoft.Data.Sqlite;

namespace AleappReader.Core.Tests;

public class VideoEditsTests
{
    [Fact]
    public void A_project_links_its_export_and_its_source_videos_by_the_path_in_the_extraction_never_by_the_name()
    {
        using var c = new SyntheticCase();
        var lava = Path.Combine(c.Report, "_lava_data.lava");
        File.WriteAllText(lava, File.ReadAllText(lava).Replace("""
            "artifacts": {
            """, """
            "artifacts": {
                "HONOR": [{
                  "artifact_key": "honorVideoEditorProjects", "name": "HONOR - Video Editor Projects", "tablename": "honorVideoEditorProjects",
                  "module": "LEXIS_HonorVideoEditor",
                  "column_map": {"exported_video": "Exported Video", "source_id": "Source ID", "source_path": "Source Path",
                                 "source_video": "Source Video", "project_file": "Project File"},
                  "record_count": 2,
                  "object_columns": [{"name": "exported_video", "type": "media"}, {"name": "source_video", "type": "media"}]
                }],
            """));
        using (var con = new SqliteConnection($"Data Source={Path.Combine(c.Report, "_lava_artifacts.db")};Pooling=False"))
        {
            con.Open();
            con.Exec("""
                CREATE TABLE "honorVideoEditorProjects" ("exported_video" TEXT, "source_id" TEXT, "source_path" TEXT, "source_video" TEXT, "project_file" TEXT);
                INSERT INTO honorVideoEditorProjects VALUES ('rx','v1','/storage/emulated/0/DCIM/Camera/a.mp4','rs','p0.json');
                INSERT INTO honorVideoEditorProjects VALUES ('rx','v2','content://media/external/video/media/7','','p0.json');
                INSERT INTO _lava_media_items VALUES ('v_out','data/media/0/Movies/out.mp4','media/out.mp4','video/mp4','',0,0,0);
                INSERT INTO _lava_media_items VALUES ('v_src','data/media/0/DCIM/Camera/a.mp4','media/a.mp4','video/mp4','',0,0,0);
                INSERT INTO _lava_media_items VALUES ('v_other','data/media/0/Download/out.mp4','media/out2.mp4','video/mp4','',0,0,0);
                INSERT INTO _lava_media_references VALUES ('rx','v_out','LEXIS_HonorVideoEditor','HONOR - Video Editor Projects','out.mp4');
                INSERT INTO _lava_media_references VALUES ('rs','v_src','LEXIS_HonorVideoEditor','HONOR - Video Editor Projects','a.mp4');
                INSERT INTO _lava_media_references VALUES ('rg','v_out','media','Media Store','out.mp4');
                INSERT INTO _lava_media_references VALUES ('rn','v_other','media','Media Store','out.mp4');
                """);
        }
        using var s = CaseSession.Open(c.Report);
        using var db = s.OpenDb();
        var media = new MediaResolver(s);
        (List<VideoEdit>, List<VideoEdit>) Of(string refId) => VideoEdits.Of(db, s.Manifest, media, media.Get(db, refId)!);

        Assert.True(VideoEdits.InCase(s.Manifest));
        var (from, used) = Of("rg"); // the export, as another artifact checked it in
        Assert.Equal(["/storage/emulated/0/DCIM/Camera/a.mp4", "content://media/external/video/media/7"], from.Select(e => e.Label));
        Assert.Empty(used);
        (from, used) = Of("rs");
        Assert.Empty(from);
        Assert.Equal([(1L, "p0.json")], used.Select(e => (e.RowId, e.Label)));
        (from, used) = Of("rn"); // same name, another file
        Assert.Empty(from);
        Assert.Empty(used);
    }
}
