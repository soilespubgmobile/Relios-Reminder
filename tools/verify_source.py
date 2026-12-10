"""Run actual XML, WAV and SQLite checks without the .NET SDK. Not a C# runtime test."""
import pathlib, re, sqlite3, tempfile, subprocess, sys, wave, traceback, json, hashlib, math, xml.etree.ElementTree as ET
from array import array
root=pathlib.Path(__file__).resolve().parents[1]
app=root/'src/Relios.App'; core=root/'src/Relios.Core'; store=(core/'Store.cs').read_text(encoding='utf-8'); total=0
report=[]

def log(message):
    print(message)
    report.append(message)

def check(name,fn):
    global total
    fn();total+=1;log('PASS '+name)

def expect(a,b):
    assert a==b,(a,b)

# Execute the actual constructor's migration SQL in order, including its notes helper.
# Version markers delimit migrations whether they occur inside or after raw SQL blocks.
notes_source=(core/'Store.Notes.cs').read_text(encoding='utf-8')
notes_schema=[sql.strip() for sql in re.findall(r'Exec\s*\(\s*"""(.*?)"""\s*,\s*tx\s*\)',notes_source,re.S)
              if re.search(r'CREATE TABLE (?:IF NOT EXISTS )?notes\s*\(',sql)]
assert notes_schema, 'Notes schema missing.'
constructor=store[:store.index('private SqliteCommand Command')]
operations=re.finditer(
    r'Exec\s*\(\s*"""(?P<raw>.*?)"""\s*,\s*tx\s*\)'
    r'|Exec\s*\(\s*"(?P<version>PRAGMA\s+user_version\s*=\s*\d+;)"\s*,\s*tx\s*\)'
    r'|(?P<notes>CreateNotesSchema\(tx\))',constructor,re.S)
schema=[];versions=[];pending_sql=[]
for operation in operations:
    sql='\n'.join(notes_schema) if operation.group('notes') else (operation.group('raw') or operation.group('version'))
    pending_sql.append(sql)
    if marker:=re.search(r'PRAGMA\s+user_version\s*=\s*(\d+)',sql):
        versions.append(int(marker.group(1)));schema.append('\n'.join(pending_sql));pending_sql=[]
assert not pending_sql and versions and versions==list(range(1,versions[-1]+1)), 'Migration versions must be sequential.'
latest_version=versions[-1]

def new_db(path=':memory:'):
    db=sqlite3.connect(path);db.execute('PRAGMA foreign_keys=ON');db.execute('PRAGMA journal_mode=WAL');db.execute('PRAGMA synchronous=FULL')
    for sql in schema:db.executescript(sql)
    return db

def add(db, n=1):
    db.executemany('INSERT INTO reminders(title,notes,category,priority,anchor,due,repeat,interval,sound,state) VALUES(?,?,?,?,?,?,?,?,?,?)',[(f'Test {i}','','Kişisel','Normal','2026-12-07T09:00:00','2026-12-07T09:00:00',0,1,1,0) for i in range(n)]);db.commit()

def xml_check():
    for f in list(root.rglob('*.csproj'))+list(root.rglob('*.xaml')):ET.parse(f)

def xaml_handlers():
    x=(app/'MainWindow.xaml').read_text(encoding='utf-8'); code='\n'.join(f.read_text(encoding='utf-8') for f in app.glob('MainWindow*.cs'))
    for h in re.findall(r'(?:Click|Closing|TextChanged|SelectionChanged|MouseDoubleClick)="([A-Za-z][A-Za-z0-9_]*)"',x):assert re.search(r'\b'+h+r'\s*\(',code),h
    keys=set(re.findall(r'x:Key="(\w+)"',(app/'App.xaml').read_text(encoding='utf-8')))
    for f in list(app.glob('*.xaml')):
        for k in re.findall(r'\{(?:Dynamic|Static)Resource (\w+)\}',f.read_text(encoding='utf-8')):assert k in keys,(f,k)
    assert (app/'SettingsWindow.cs').exists()

def wav_check():
    folder=app/'Sounds';manifest=json.loads((folder/'manifest.json').read_text(encoding='utf-8'))
    tones=manifest['tones'];expect(len(tones),10);expect(manifest['default_id'],'gentle-tone');expect(manifest['default_app_volume_percent'],40)
    expect(len({t['id'] for t in tones}),10);expect(len({t['sha256'] for t in tones}),10)
    expect({p.name for p in folder.glob('*.wav')},{t['file'] for t in tones})
    for tone in tones:
        path=folder/tone['file'];expect(path.stem,tone['id']);expect(hashlib.sha256(path.read_bytes()).hexdigest(),tone['sha256'])
        with wave.open(str(path)) as w:
            expect(w.getnchannels(),1);expect(w.getsampwidth(),2);expect(w.getframerate(),44100);expect(w.getcomptype(),'NONE')
            frames=w.getnframes();assert 1.5<=frames/44100<=3.5
            pcm=array('h',w.readframes(frames));expect(len(pcm),frames)
            if sys.byteorder!='little':pcm.byteswap()
        samples=[x/32768 for x in pcm]
        # Signal checks, not a claim about anyone's subjective reaction to a sound.
        assert .08<max(map(abs,samples))<.75,tone['id']
        assert .025<math.sqrt(sum(x*x for x in samples)/len(samples))<.20,tone['id']
        assert abs(sum(samples)/len(samples))<.001,tone['id']
        expect(pcm[0],0);expect(pcm[-1],0)
        assert max(map(abs,samples[:220]))<.025,tone['id']
        assert max(map(abs,samples[-441:]))<.005,tone['id']
        assert max(abs(samples[i]-samples[i-1]) for i in range(1,len(samples)))<.20,tone['id']

def migration_check():
    db=sqlite3.connect(':memory:');db.execute('PRAGMA foreign_keys=ON');db.executescript(schema[0]);add(db)
    for sql in schema[1:]:db.executescript(sql)
    expect(db.execute('PRAGMA user_version').fetchone()[0],latest_version)
    expect(db.execute('SELECT title,scheduled,weekmask,exceptions FROM reminders').fetchone(),('Test 0',1,62,''))
    expect(db.execute('PRAGMA integrity_check').fetchone()[0],'ok');db.close()

pending_insert=re.search(r'Exec\("(INSERT OR IGNORE INTO pending.*?)",tx,',store).group(1)
ready_query=re.search(r'const string PendingSql="(.*?)";',store).group(1)+' WHERE r.state=0 AND r.deleted=0 AND p.available_at<=$now ORDER BY p.available_at,p.id;'
now='2026-12-07T09:00:00.0000000Z';later='2026-12-08T09:00:00.0000000Z';wall='2026-12-07T09:00:00'

def ready(db,at=now):return db.execute(ready_query,{'now':at}).fetchall()
def insert(db,id=1,w=wall,at=now):db.execute(pending_insert,{'id':id,'wall':w,'at':at,'s':0})

def unique_check():
    db=new_db();add(db);insert(db);insert(db);expect(len(ready(db)),1);db.close()

def rollback_check():
    db=new_db();add(db);insert(db);db.execute('UPDATE reminders SET scheduled=0');db.rollback();expect(len(ready(db)),0);expect(db.execute('SELECT scheduled FROM reminders').fetchone()[0],1);db.close()

def restart_check():
    with tempfile.TemporaryDirectory() as d:
        p=pathlib.Path(d)/'rel.db';db=new_db(p);add(db);insert(db);db.execute('UPDATE reminders SET scheduled=0');db.commit();db.close();db=sqlite3.connect(p);expect(len(ready(db)),1);expect(db.execute('SELECT scheduled FROM reminders').fetchone()[0],0);db.close()

def snooze_check():
    db=new_db();add(db);insert(db);db.execute('UPDATE pending SET available_at=?,snoozed=1',(later,));expect(len(ready(db)),0);insert(db,w='2026-12-08T09:00:00',at=later);expect(len(ready(db,later)),2);db.close()

def pause_trash_check():
    db=new_db();add(db);insert(db);db.execute('UPDATE reminders SET state=1');expect(len(ready(db)),0);db.execute('UPDATE reminders SET state=0');expect(len(ready(db)),1);db.execute('UPDATE reminders SET deleted=1');expect(len(ready(db)),0);db.execute('DELETE FROM reminders');expect(db.execute('SELECT count(*) FROM pending').fetchone()[0],0);db.close()

def completion_check():
    db=new_db();add(db);insert(db);db.execute('UPDATE reminders SET scheduled=0');db.execute('DELETE FROM pending WHERE id=1');sql=re.search(r'Exec\("(UPDATE reminders SET state=2 WHERE.*?)",tx,',store).group(1);db.execute(sql,{'id':1});expect(db.execute('SELECT state FROM reminders').fetchone()[0],2);db.close()

def backup_check():
    db=new_db();add(db);insert(db);db.commit();copy=sqlite3.connect(':memory:');db.backup(copy);expect(len(ready(copy)),1);expect(copy.execute('PRAGMA integrity_check').fetchone()[0],'ok');db.close();copy.close()

def load_check():
    db=new_db();add(db,10000);[insert(db,i) for i in range(1,101)];expect(len(ready(db)),100);expect(db.execute('SELECT count(*) FROM reminders').fetchone()[0],10000);expect(db.execute('PRAGMA integrity_check').fetchone()[0],'ok');db.close()

def crash_check():
    with tempfile.TemporaryDirectory() as d:
        p=pathlib.Path(d)/'rel.db';db=new_db(p);add(db);db.close()
        code='import sqlite3,sys,os; c=sqlite3.connect(sys.argv[1]);c.execute("BEGIN IMMEDIATE");c.execute("UPDATE reminders SET scheduled=0");os._exit(0)'
        subprocess.run([sys.executable,'-c',code,str(p)],check=True)
        db=sqlite3.connect(p);expect(db.execute('SELECT scheduled FROM reminders').fetchone()[0],1);expect(db.execute('PRAGMA integrity_check').fetchone()[0],'ok');db.close()

def offline_check():
    network_apis = re.compile(
        r'\b(?:System\s*\.\s*Net|Windows\s*\.\s*Networking|HttpClient|HttpWebRequest|WebClient|'
        r'WebRequest|TcpClient|TcpListener|UdpClient|ClientWebSocket|WebView2|WinHttp|WinInet|'
        r'WSAStartup|ws2_32|urlmon|WinHttpOpen|InternetOpen|URLDownloadToFile)\b',
        re.IGNORECASE)
    for f in root.glob('src/**/*.cs'):
        if 'obj' in f.parts or 'bin' in f.parts:
            continue
        assert not network_apis.search(f.read_text(encoding='utf-8')), f

def pending_migration_check():
    db=sqlite3.connect(':memory:');db.execute('PRAGMA foreign_keys=ON')
    for sql in schema[:2]:db.executescript(sql)
    add(db);insert(db);db.execute('UPDATE pending SET snoozed=1');db.commit()
    for sql in schema[2:]:db.executescript(sql)
    expect(len(ready(db)),1)
    expect(db.execute('SELECT snoozed,shown_at FROM pending').fetchone(),(1,None))
    db.close()

def shown_audit_check():
    db=new_db();add(db);insert(db)
    sql='UPDATE pending SET shown_at=? WHERE id=1 AND shown_at IS NULL'
    expect(db.execute(sql,(now,)).rowcount,1)
    expect(db.execute(sql,(later,)).rowcount,0)
    db.execute('UPDATE pending SET shown_at=NULL,available_at=?,snoozed=1',(later,))
    expect(db.execute(sql,(later,)).rowcount,1);db.close()

def notes_backup_check():
    db=new_db()
    db.execute('INSERT INTO notes(title,content,search_text,created_at,updated_at) VALUES(?,?,?,?,?)',
               ('Not', 'İstanbul\nİkinci satır', 'NOT İSTANBUL İKİNCİ SATIR',now,now))
    db.commit();copy=sqlite3.connect(':memory:');db.backup(copy)
    expect(copy.execute('SELECT title,content,revision FROM notes').fetchone(),('Not','İstanbul\nİkinci satır',1))
    expect(copy.execute('PRAGMA integrity_check').fetchone()[0],'ok')
    db.close();copy.close()

checks=[
    ('XML project and WPF files',xml_check),
    ('WPF handlers and resource references',xaml_handlers),
    ('Ten distinct embedded PCM tones with clean fades and unclipped waveforms',wav_check),
    ('SQLite migrations retain existing reminders',migration_check),
    ('SQLite v2 migration retains snoozed pending alarms',pending_migration_check),
    ('Unique pending occurrence',unique_check),
    ('Atomic rollback',rollback_check),
    ('Persistent pending after reopen',restart_check),
    ('Snooze independent pending rows',snooze_check),
    ('Paused/deleted alarms suppressed and cascade deletion',pause_trash_check),
    ('One-time completion transition',completion_check),
    ('Shown audit marker and snooze redelivery',shown_audit_check),
    ('SQLite backup and integrity',backup_check),
    ('Notes included in full SQLite backup',notes_backup_check),
    ('10,000 records and 100 pending alarms (SQL only)',load_check),
    ('Abrupt process exit before transaction commit',crash_check),
    ('Source network API scan (not runtime proof)',offline_check),
]
status=0
try:
    for name,fn in checks:check(name,fn)
    log(f'{total}/{len(checks)} passed. This command does not compile C# or execute Windows tests.')
except Exception:
    status=1
    log(f'FAIL after {total}/{len(checks)} checks:')
    log(traceback.format_exc())
finally:
    reports=root/'artifacts';reports.mkdir(exist_ok=True)
    (reports/'source-tests.txt').write_text('\n'.join(report)+'\n',encoding='utf-8')
sys.exit(status)
