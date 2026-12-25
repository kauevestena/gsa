"""Original GSA instrumental radio compositions. No samples or external music."""
from pathlib import Path
import numpy as np
from scipy import signal
import wave, subprocess, hashlib, json

SR=44100
OUT=Path(__file__).resolve().parent
TAU=2*np.pi
def hz(note):return 440*2**((note-69)/12)
def shape(t,d,a=.012,r=.06):
    return np.minimum(1,t/a)*np.clip((d-t)/r,0,1)
def voice(note,d,kind,rng):
    t=np.arange(int(SR*d))/SR;f=hz(note);p=TAU*f*t
    if kind=="bass":
        x=np.sin(p)+.24*np.sin(2*p)+.07*np.sin(3*p)
        x*=shape(t,d,.009,.08)*np.exp(-1.25*t)
    elif kind=="keys":
        x=np.sin(p+.36*np.exp(-t*4)*np.sin(p*2.006))+.19*np.sin(p*2.002)*np.exp(-t*6)+.055*np.sin(p*3.01)*np.exp(-t*8)
        x*=shape(t,d,.009,.16)*np.exp(-2.4*t)
    elif kind=="pluck":
        x=(np.sin(p)+.31*np.sin(2*p)+.20*np.sin(3*p)+.064*np.sin(5*p))*np.exp(-6*t)
        x*=shape(t,d,.005,.07)
    elif kind=="pad":
        x=sum(np.sin(p*r+q)/3 for r,q in [(0.997,.2),(1.001,1.2),(1.004,2.1)])+.12*np.sin(p*2)
        x*=shape(t,d,.24,.42)
    elif kind=="lead":
        p+=.12*np.sin(TAU*5.6*t)*np.minimum(t*4,1)
        x=np.sin(p)+.23*np.sin(2*p+.3)+.09*np.sin(3*p)
        x*=shape(t,d,.018,.10)*np.exp(-.7*t)
    else: raise ValueError(kind)
    return x

def percussion(kind,rng):
    dur={"kick":.35,"snare":.24,"hat":.085,"shaker":.12}[kind]
    t=np.arange(int(SR*dur))/SR
    if kind=="kick":
        phase=TAU*(48*t+52*(1-np.exp(-t*32))/32)
        x=np.sin(phase)*np.exp(-t*13)+rng.normal(0,.025,len(t))*np.exp(-t*180)
    elif kind=="snare":
        n=signal.sosfilt(signal.butter(2,[900,8500],btype="bandpass",fs=SR,output="sos"),rng.normal(0,1,len(t)))
        x=.65*n*np.exp(-t*18)+.19*np.sin(TAU*174*t)*np.exp(-t*26)
    else:
        n=signal.sosfilt(signal.butter(2,6200,btype="highpass",fs=SR,output="sos"),rng.normal(0,1,len(t)))
        x=n*np.exp(-t*(65 if kind=="hat" else 35))*.45
    return x*shape(t,dur,.002,.025)

tracks=[
 {"id":"geo_sunline","station":"radio.station.geodesia","title":"Sunline Traverse","bpm":108,"style":"warm retro pop-funk","seed":12073,"master_gain_db":-6.71,"key":50,
  "chords":[[0,4,7,11],[5,9,12,16],[2,5,9,12],[7,11,14,17]],"b":[0,0,7,0,12,7],"motif":[7,9,11,14,12,9,7,4],"lead":"pluck"},
 {"id":"multi_echo_grid","station":"radio.station.multicaminho","title":"Echo Grid","bpm":122,"style":"night-drive analog synthwave","seed":43327,"master_gain_db":-5.91,"key":45,
  "chords":[[0,3,7,10],[8,12,15,19],[3,7,10,14],[10,14,17,21]],"b":[0,0,12,7,0,7,12,7],"motif":[0,7,10,12,15,12,10,7],"lead":"lead"},
 {"id":"onda_blue_meridian","station":"radio.station.onda","title":"Blue Meridian","bpm":86,"style":"late-night electric-piano lounge","seed":98119,"master_gain_db":-6.46,"key":48,
  "chords":[[0,3,7,10,14],[5,8,12,15,19],[10,14,17,21],[3,7,10,14]],"b":[0,7,12,7],"motif":[3,7,10,14,12,10,7,3],"lead":"keys"}]
def mix(c):
    rng=np.random.default_rng(c["seed"]);beat=60/c["bpm"];bars=32;length=bars*4*beat
    a=np.zeros((int(SR*(length+2)),2),np.float64)
    def put(t,x,amp,pan=0):
        start=round(t*SR)
        if start<0 or start>=len(a):return
        x=x[:len(a)-start];a[start:start+len(x)] += x[:,None]*amp*np.array([np.sqrt((1-pan)/2),np.sqrt((1+pan)/2)])
    def note(t,n,d,k,amp,pan=0):
        x=voice(n,d,k,rng);put(t,x,amp,pan)
        if k in ("keys","lead","pluck"):
            put(t+beat*.375,x,amp*.17,-pan*.75);put(t+beat*.75,x,amp*.07,pan*.55)
    def drum(t,k,amp,pan=0):put(t,percussion(k,rng),amp,pan)
    for b in range(bars):
        start=b*4*beat;ch=c["chords"][(b//2)%4];root=c["key"]+ch[0];section=b//8
        quiet=b<2 or 16<=b<18 or b>=30
        # Section changes, not a repeated four-note loop.
        for i,n in enumerate(ch):
            note(start,n+c["key"]+12,beat*3.8,"pad",.048 if section!=2 else .067,(-1)**i*.55)
        rhythm=[.0,1.5,2.5,3.35] if c["bpm"]!=122 else [.0,.75,1.5,2.0,3.0,3.5]
        if not quiet:
            for q in rhythm:
                for i,n in enumerate(ch[1:]):
                    note(start+q*beat,n+c["key"]+12,beat*.53,"keys",.064,(-1)**i*.35)
            for i in range(len(c["b"])):
                q=i*4/len(c["b"]);off=c["b"][(i+b%2)%len(c["b"])]
                note(start+q*beat,root-12+off,beat*.43 if c["bpm"]==122 else beat*.65,"bass",.19)
            for q in ([0,1.5,2,3.5] if c["bpm"]==108 else [0,1,2,3] if c["bpm"]==122 else [0,2.5]):
                drum(start+q*beat,"kick",.24)
            for q in [1,3]:drum(start+q*beat,"snare",.16,-.05)
            for i in range(8):
                q=i*.5+(0.04 if i%2 and c["bpm"]!=122 else 0)
                drum(start+q*beat,"hat" if i%2==0 else "shaker",.09 if i%2==0 else .057,.31*(-1)**i)
        if b%8 in (2,3,4,5,7) and b<30:
            # Phrase contours change by section; original invented pitches.
            seq=c["motif"] if section in (0,3) else c["motif"][::-1] if section==1 else [v+2 if i%3==0 else v for i,v in enumerate(c["motif"])]
            slots=[.25,.85,1.5,2.35,3.10] if b%2==0 else [.0,1.05,1.8,2.75,3.35]
            for i,q in enumerate(slots):
                n=seq[(i+(b%4)*2)%len(seq)]
                note(start+q*beat,c["key"]+24+n,beat*(.34 if c["id"]!="onda_blue_meridian" else .62),c["lead"],.105, -.20 if i%2 else .18)
        if b%8==7 and b<30:
            for q in [3.25,3.5,3.75]:drum(start+q*beat,"snare",.06+(q-3.25)*.06)
    a= a[:int(SR*length)]
    # Stereo short diffusion, bounded and identical original source.
    for delay,gain in [(0.037,.08),(.073,.05),(.119,.04)]:
        k=round(SR*delay);a[k:]+=a[:-k,::-1]*gain
    fade=round(SR*.8);a[:fade]*=np.linspace(0,1,fade)[:,None];a[-fade:]*=np.linspace(1,0,fade)[:,None]
    # Gentle saturation and -1 dBFS ceiling, coherent rather than clipping.
    peak=float(np.max(np.abs(a)));a=np.tanh(a/max(peak,.001)*1.4);a*=.86/np.max(np.abs(a))
    # Individually measured, static mastering gain to about -18 LUFS.
    # Preserve the musical dynamics without clipping or limiter pumping.
    a*=10**(c["master_gain_db"]/20)
    pcm=(a*32767).astype("<i2");wav=OUT/(c["id"]+".wav");ogg=OUT/(c["id"]+".ogg")
    with wave.open(str(wav),"wb") as o:o.setnchannels(2);o.setsampwidth(2);o.setframerate(SR);o.writeframes(pcm.tobytes())
    subprocess.run(["ffmpeg","-v","error","-y","-i",str(wav),"-c:a","libvorbis","-q:a","4","-metadata","title="+c["title"],"-metadata","artist=GSA original procedural soundtrack",str(ogg)],check=True)
    return {"track_id":c["id"],"station_key":c["station"],"title":c["title"],"creator":"GSA original procedural soundtrack (AI-assisted composition)","rights_basis":"original composition and synthesis; no third-party samples","provenance":"compose_radio.py deterministic synthesis; seed "+str(c["seed"]),"relative_packaged_path":ogg.name,"sha256":hashlib.sha256(ogg.read_bytes()).hexdigest(),"duration_s":round(len(a)/SR,6),"peak":float(np.max(abs(a))),"rms":float(np.sqrt(np.mean(a*a)))}

if __name__=="__main__":
    manifest=[mix(c) for c in tracks]
    (OUT/"manifest.json").write_text(json.dumps(manifest,indent=2)+"\n")
    print(json.dumps(manifest,indent=2))
