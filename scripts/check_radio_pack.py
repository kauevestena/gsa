"""Verify packaged original recording provenance and Ogg/Vorbis durations."""
import hashlib
import json
from pathlib import Path
import struct

root=Path("game")
manifest=json.loads((root/"radio/manifest.json").read_text())
ids=("radio.station.geodesia","radio.station.multicaminho","radio.station.onda")
assert (root/"export_presets.cfg").read_text().count("radio/manifest.json") == 2
assert len(manifest)==3 and tuple(r["station_key"] for r in manifest)==ids
assert len({r["track_id"] for r in manifest})==3
for row in manifest:
    assert set(row)=={"track_id","station_key","relative_path","title","creator","rights_basis","provenance","sha256","duration_s"}
    assert all(row[k] for k in row)
    path=Path(row["relative_path"])
    assert path.parent==Path("radio") and path.suffix==".ogg"
    data=(root/path).read_bytes()
    assert hashlib.sha256(data).hexdigest()==row["sha256"]
    offset=0;pages=0;last=0;serial=None
    while offset<len(data):
        assert data[offset:offset+4]==b"OggS" and data[offset+4]==0
        flags=data[offset+5]
        granule,stream,sequence=struct.unpack_from("<QII",data,offset+6)
        segments=data[offset+26];begin=offset+27+segments
        size=sum(data[offset+27:begin]);end=begin+size
        assert end<=len(data) and sequence==pages
        if pages==0:
            assert flags&2 and data[begin:begin+7]==b"\x01vorbis"
            assert data[begin+11]==2 and struct.unpack_from("<I",data,begin+12)[0]==44100
            serial=stream
        assert stream==serial
        if granule!=2**64-1:last=granule
        pages+=1;offset=end
    assert flags&4 and offset==len(data) and abs(last/44100-row["duration_s"])<1e-5
    assert 60<row["duration_s"]<120
print("GSA_ORIGINAL_RADIO_FILE_MANIFEST_PASS 3")
