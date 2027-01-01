const fs=require('fs');const d=require('docx');
const {Document,Packer,Paragraph,TextRun,Table,TableRow,TableCell,ImageRun,WidthType,ShadingType,BorderStyle,AlignmentType,HeadingLevel,LevelFormat,Footer,PageNumber,VerticalAlign,ExternalHyperlink}=d;
const VERSION="0.11";   // same as bundleVersion in Unity
const CODE=process.env.CODE||"Consolas";const F="Arial",BLUE="0B5394",DARK="1F2A37",GREY="5B6675",W=9638;
const LAT=/[A-Za-z0-9\\\/~][\x21-\x7E]*(?:(?<![.,:;])\s+(?:[>+=&\/]\s+)?[A-Za-z0-9\\\/][\x21-\x7E]*)*/g;
function plain(t,o){const out=[];let i=0;
  const heb=s=>s&&out.push(new TextRun({text:/[\u0590-\u05FF]/.test(s)?s:'\u200F'+s+'\u200F',font:F,rightToLeft:true,...o,boldComplexScript:o.bold}));
  for(const m of t.matchAll(LAT)){let s=m[0];const tr=s.match(/[.,:;)(]+$/);let len=s.length;if(tr){len-=tr[0].length;s=s.slice(0,len)}
    heb(t.slice(i,m.index));out.push(new TextRun({text:/^[A-Za-z0-9]/.test(s)?s:'\u200E'+s,font:F,...o}));i=m.index+len}
  heb(t.slice(i));return out}
// `path or address`, *UI label*, [url]
function R(t,o={}){const out=[];for(const p of t.split(/(`[^`]+`|\*[^*]+\*|\[[^\]]+\])/)){if(!p)continue;
  if(p[0]=='`')out.push(new TextRun({text:p.slice(1,-1),font:CODE,...o,color:o.color||"7A3E00"}));
  else if(p[0]=='*')out.push(...plain(p.slice(1,-1),{...o,bold:true,color:o.color||DARK}));
  else if(p[0]=='['){const u=p.slice(1,-1);out.push(new ExternalHyperlink({link:u.startsWith('http')?u:'https://'+u,children:[new TextRun({text:u,font:F,...o,color:"0563C1",underline:{}})]}))}
  else out.push(...plain(p,o))}return out}
const P=(t,o={},r={})=>new Paragraph({bidirectional:true,alignment:AlignmentType.LEFT,spacing:{after:120,line:276},...o,children:R(t,{size:21,sizeComplexScript:21,...r})});
const H=(t,o={})=>new Paragraph({heading:HeadingLevel.HEADING_1,bidirectional:true,alignment:AlignmentType.LEFT,...o,border:{bottom:{style:BorderStyle.SINGLE,size:8,color:"BBD3EA",space:3}},children:R(t,{size:30,sizeComplexScript:30,bold:true,color:BLUE})});
const H2=(t,o={})=>new Paragraph({...o,heading:HeadingLevel.HEADING_2,bidirectional:true,alignment:AlignmentType.LEFT,children:R(t,{size:24,sizeComplexScript:24,bold:true,color:DARK})});
let li=0;const steps=(...a)=>{li++;const inst=li;return a.map(t=>P(t,{numbering:{reference:"s",level:0,instance:inst},spacing:{after:90,line:276}}))};
const none={style:BorderStyle.NONE,size:0,color:"auto"},NB={top:none,bottom:none,left:none,right:none};
const cell=(w,ch,o={})=>new TableCell({width:{size:w,type:WidthType.DXA},margins:{top:70,bottom:70,left:130,right:130},verticalAlign:VerticalAlign.CENTER,children:ch,...o});
const cp=(t,r={})=>P(t,{spacing:{after:0,line:264}},{size:20,sizeComplexScript:20,...r});
function T(ws,head,rows){const b={style:BorderStyle.SINGLE,size:4,color:"D5DEE8"};
 return new Table({visuallyRightToLeft:true,columnWidths:ws,width:{size:W,type:WidthType.DXA},borders:{top:b,bottom:b,left:none,right:none,insideHorizontal:b,insideVertical:none},rows:[
  new TableRow({tableHeader:true,cantSplit:true,children:head.map((h,i)=>cell(ws[i],[cp(h,{bold:true,color:"FFFFFF"})],{shading:{type:ShadingType.CLEAR,fill:BLUE}}))}),
  ...rows.map((r,k)=>new TableRow({cantSplit:true,children:r.map((c,i)=>cell(ws[i],[cp(c,i==0?{bold:true}:{})],{shading:{type:ShadingType.CLEAR,fill:k%2?"FFFFFF":"F2F6FA"}}))}))]})}
function note(t,kind="i"){const [fill,col]={i:["EAF3FB",BLUE],w:["FFF4E0","D98200"],g:["E9F7EE","2E8B57"]}[kind];
 return [new Table({visuallyRightToLeft:true,columnWidths:[110,W-110],width:{size:W,type:WidthType.DXA},borders:{...NB,insideHorizontal:none,insideVertical:none},rows:[new TableRow({cantSplit:true,children:[
  new TableCell({width:{size:110,type:WidthType.DXA},shading:{type:ShadingType.CLEAR,fill:col},children:[new Paragraph({children:[]})]}),
  cell(W-110,[cp(t)],{shading:{type:ShadingType.CLEAR,fill},margins:{top:110,bottom:110,left:160,right:160}})]})]}),gap()]}
const gap=(n=120)=>new Paragraph({spacing:{before:0,after:0,line:n,lineRule:"exact"},children:[]});
const img=(f,w,h,alt,o={})=>new Paragraph({alignment:AlignmentType.CENTER,spacing:{before:80,after:60},...o,children:[new ImageRun({type:f.endsWith(".jpg")?"jpg":"png",data:fs.readFileSync('img/'+f),transformation:{width:w,height:h},altText:{title:alt,description:alt,name:alt}})]});
const cap=t=>P(t,{alignment:AlignmentType.CENTER,spacing:{after:160}},{size:18,sizeComplexScript:18,color:GREY});
const fig=(f,w,alt,o={})=>{const b=fs.readFileSync('img/'+f);const {w:W0,h:H0}=dims[f];return new Paragraph({alignment:AlignmentType.CENTER,spacing:{before:120,after:80},keepNext:true,...o,children:[new ImageRun({type:f.endsWith('.jpg')?'jpg':'png',data:b,transformation:{width:w,height:Math.round(w*H0/W0)},altText:{title:alt,description:alt,name:alt}})]})};
const dims=JSON.parse(fs.readFileSync('dims.json'));
// numbered legend under a figure, two columns, read right to left
const num=n=>new Paragraph({alignment:AlignmentType.CENTER,spacing:{after:0},children:[new TextRun({text:String(n),font:F,bold:true,size:20,sizeComplexScript:20,color:"FFFFFF"})]});
function legend(items){const a=460,w=(W-2*a)/2,rows=[];const half=Math.ceil(items.length/2);const e={style:BorderStyle.SINGLE,size:12,color:"FFFFFF"};
 const nc=i=>new TableCell({width:{size:a,type:WidthType.DXA},verticalAlign:VerticalAlign.CENTER,margins:{top:50,bottom:50,left:40,right:40},shading:{type:ShadingType.CLEAR,fill:i<items.length?"FF6A00":"FFFFFF"},children:[i<items.length?num(i+1):new Paragraph({children:[]})]});
 const tc=i=>cell(w,[i<items.length?cp(items[i],{size:19,sizeComplexScript:19}):new Paragraph({children:[]})],{shading:{type:ShadingType.CLEAR,fill:i<items.length?"FFF3EA":"FFFFFF"},margins:{top:50,bottom:50,left:120,right:120}});
 for(let i=0;i<half;i++)rows.push(new TableRow({cantSplit:true,children:[nc(i),tc(i),nc(i+half),tc(i+half)]}));
 return [new Table({visuallyRightToLeft:true,columnWidths:[a,w,a,w],width:{size:W,type:WidthType.DXA},borders:{top:e,bottom:e,left:e,right:e,insideHorizontal:e,insideVertical:e},rows}),gap(200)]}
const dark=(t,r,o)=>P(t,{spacing:{after:0,line:300},...o},{color:"FFFFFF",...r});
const c=[];
c.push(new Table({visuallyRightToLeft:true,columnWidths:[W],width:{size:W,type:WidthType.DXA},borders:{...NB,insideHorizontal:none,insideVertical:none},rows:[new TableRow({children:[cell(W,[
  dark("Forge.ai",{size:60,sizeComplexScript:60,bold:true},{spacing:{after:40}}),
  dark("מדריך התקנה והרצה",{size:34,sizeComplexScript:34,bold:true},{spacing:{after:60}}),
  dark("סימולטור רכב אוטונומי עם ArduPilot, QGroundControl, ROS 2 / Foxglove ו-VeloView · גרסה "+VERSION+"",{size:20,sizeComplexScript:20,color:"CFE2F3"})],
  {shading:{type:ShadingType.CLEAR,fill:"0B2E4F"},margins:{top:260,bottom:260,left:320,right:320}})]})]}));
c.push(img('hero.png',642,330,'הרכב בסימולציה, מפת עספיא',{spacing:{before:0,after:200}}));
c.push(P("המדריך מלווה אותך מפריסת החבילה במחשב חדש ועד הרצה מלאה: רכב שנוסע משימה עם ArduPilot, ונתוני החיישנים שלו מוצגים בזמן אמת בכלים חיצוניים. כל שלב עומד בפני עצמו, ואפשר לעצור אחרי כל אחד מהם."));
c.push(T([1900,W-1900],["שלב","מה מקבלים"],[
 ["התקנה","פעם אחת לכל מחשב (פרק 2)"],
 ["נהיגה ידנית","הסימולטור פועל ואתה נוהג במקלדת (פרק 3)"],
 ["נסיעה אוטומטית","ArduPilot נוסע משימה מ-QGroundControl (פרק 4)"],
 ["Foxglove","ענן נקודות, מיקום על מפה ונתוני IMU דרך ROS 2 (פרק 5)"],
 ["VeloView","ה-LiDAR בכלי של יצרן החיישן (פרק 6)"]]));

c.push(H("1. לפני שמתחילים",{pageBreakBefore:true}),H2("דרישות"));
c.push(T([2300,W-2300],["נושא","נדרש"],[
 ["מערכת הפעלה","Windows 10 או Windows 11, גרסת 64 ביט"],
 ["כרטיס מסך","תמיכה ב-DirectX 12; מומלץ NVIDIA RTX עם מנהל התקן עדכני"],
 ["מקום בדיסק","כ-6GB פנויים בזמן הפריסה. החבילה הפרוסה תופסת כ-4.1GB"],
 ["אינטרנט","רק להורדת Foxglove ולכניסה לחשבון, ולרקע המפה ב-Foxglove. הסימולציה עצמה פועלת ללא רשת"]]),gap(200));
c.push(H2("מה יש בחבילה"));
c.push(T([4620,W-4620],["קובץ או תיקייה","תפקיד"],[
 ["`Start Forge.bat`","מפעיל את הסימולטור. מכאן מתחילים תמיד"],
 ["`Start Foxglove Bridge.bat`","הגשר ל-Foxglove, להפעלה ידנית. בדרך כלל Forge מפעיל אותו בעצמו"],
 ["`Start VeloView.bat`","ה-LiDAR ב-VeloView. אותה פעולה כמו הלחצן VELOVIEW"],
 ["`Forge.ai_User_Guide_he.pdf`","המדריך הזה. נפתח גם מתוך Forge, בלחצן USER GUIDE או במקש F1"],
 ["`Forge`","הסימולטור, קובץ ההגדרות `config.json` וההקלטות"],
 ["`SITL`","ArduPilot Rover. Forge מפעיל אותו בעצמו"],
 ["`QGC`","QGroundControl. Forge מפעיל אותו בעצמו"],
 ["`FoxgloveBridge`","הגשר עצמו. אין צורך להתקין ROS 2"],
 ["`VeloView`","תוכנת VeloView"],
 ["`Docs`","מדריך המפעיל, המשימה לדוגמה, תצלום האוויר של עספיא, תצוגת Foxglove, כיול VeloView ורישיונות"]]));

c.push(H("2. התקנה",{pageBreakBefore:true}),P("החבילה אינה דורשת התקנה: פורסים ומפעילים. רק Foxglove מותקן בנפרד."),H2("פריסת החבילה"));
c.push(...steps("לחץ לחיצה ימנית על קובץ ה-zip, בחר *Properties* (מאפיינים), סמן *Unblock* (בטל חסימה) אם האפשרות מופיעה, ואשר.",
 "פרוס את הקובץ לתיקייה עם נתיב קצר, באנגלית וללא רווחים. מומלץ: `C:\\Forge`",
 "ודא ש-`Start Forge.bat` נמצא ישירות בתיקייה שבחרת."));
c.push(gap(80),...note("אל תפרוס ל-Program Files או לתיקייה מסונכרנת כמו OneDrive, ואל תפעיל מתוך ה-zip. החבילה כותבת הקלטות ומשימות לתיקייה שלה.","w"));
c.push(H2("אישורים בהפעלה הראשונה"));
c.push(T([3100,W-3100],["חלון","מה לעשות"],[
 ["Windows protected your PC","*More info* ואז *Run anyway*. החלון מופיע כי התוכנה אינה חתומה דיגיטלית"],
 ["Windows Firewall","לאשר ברשתות פרטיות (*Private networks*). ייתכן חלון נפרד ל-Forge, ל-ArduRover, ל-QGroundControl, לגשר ול-VeloView"],
 ["הגדרות ראשונות של QGroundControl","לאשר את ברירות המחדל"]]),gap(200));
c.push(H2("התקנת Foxglove"),P("נדרש רק למי שרוצה לראות את נתוני ROS 2. Foxglove אינו כלול בחבילה, ומורידים אותו ישירות מהיצרן."));
c.push(...steps("הורד את גרסת Windows מהכתובת [https://foxglove.dev/download] והתקן.","פתח את Foxglove, צור חשבון חינמי או היכנס לחשבון קיים."));

c.push(H("3. הרצה ראשונה: נהיגה ידנית",{pageBreakBefore:true}));
c.push(...steps("הפעל את `Start Forge.bat`",
 "במסך הכניסה בדוק את ההגדרות שמסומנות באיור.",
 "לחץ *LAUNCH SIMULATION* והמתן לטעינת המפה. הטעינה הראשונה ארוכה יותר.",
 "החזק *Alt* להתנעה, ונהג עם *W A S D*."));
c.push(fig('a_lobby.jpg',560,'מסך הכניסה של Forge עם סימון ההגדרות'),...legend([
 "*Environment*: המפה. בחר IsfaiaFull (עספיא)",
 "*Vehicle Type*: סוג הרכב. המשימה לדוגמה כוונה ל-RTS24 Truck",
 "*ARDUPILOT*: מי נוהג. כל לחיצה מחליפה ערך. בהרצה ראשונה בחר OFF",
 "*ROS 2 OUTPUT*: השאר על ON. נדרש ל-Foxglove",
 "*Host*: הרצה על מחשב אחד",
 "*LAUNCH SIMULATION*: טעינת המפה והתחלה",
 "*FOXGLOVE* ו-*VELOVIEW*: פתיחת כלי החיישנים, כשהם כבר מוגדרים ל-Forge",
 "*USER GUIDE*: פתיחת המדריך הזה. גם במקש F1"]));
c.push(H2("מסך הנהיגה",{pageBreakBefore:true}),fig('b_drive.jpg',640,'מסך הנהיגה עם סימון האזורים'),...legend([
 "מי נוהג עכשיו: אתה או ArduPilot",
 "מצלמות החיישנים. כבויות בהתחלה: רחף מעל אריח וסמן *On*",
 "*Enlarge*: הגדלת המצלמה. *Back* מחזיר לתצוגת כל המצלמות",
 "נתוני החיישנים: INS, גלגלים ו-LiDAR",
 "רשימת המקשים",
 "מהירות והילוך",
 "*START REPLAY*: הצגה חוזרת של הנסיעה",
 "*FOXGLOVE* ו-*VELOVIEW*: פתיחת כלי החיישנים (פרקים 5 ו-6)",
 "*USER GUIDE*: פתיחת המדריך"]));
c.push(H2("המקשים העיקריים"));
c.push(T([2700,W-2700],["מקש","פעולה"],[
 ["W A S D","האצה, בלימה ונסיעה לאחור, היגוי"],["Space","בלם יד"],["V","החלפת מצלמה"],
 ["T","הקפצת הרכב לנקודה שלוחצים עליה"],
 ["F6","החלפת נהג: ArduPilot או המקלדת"],["F7","אישור או חסימה של נסיעת ArduPilot"],["F8","פאנל ROS 2"],["F1","פתיחת המדריך"]]),gap());
c.push(...note("הרכב מגיב למקלדת, ומצלמה שהדלקת מציגה תמונה? ההתקנה תקינה.","g"));

c.push(H("4. נסיעה אוטומטית: ArduPilot ו-QGroundControl",{pageBreakBefore:true}),P("Forge מפעיל את ArduPilot ואת QGroundControl בעצמו. אין צורך לפתוח אותם מראש."));
c.push(...steps("סגור הרצה קודמת והפעל את `Start Forge.bat`",
 "במסך הכניסה העבר את *ARDUPILOT* ל-*QGC* ולחץ *LAUNCH SIMULATION*. חלון ArduRover נפתח ממוזער, ואין לסגור אותו.",
 "ב-QGroundControl פתח *Plan > Open*, בחר בקובץ `isfiya_street.waypoints` מתיקיית `Docs` ולחץ *Upload*. נדרש פעם אחת; המשימה נשמרת.",
 "חזור למסך הראשי, המתן ל-*Ready To Fly* ובצע *Arm*.",
 "ב-Forge לחץ *F7* כדי לאשר ל-ArduPilot לנסוע.",
 "ב-QGroundControl בחר *Start Mission* ואשר."));
c.push(fig('d_qgc.jpg',500,'מסך QGroundControl עם סימון האזורים'),...legend([
 "סמל ה-Q: תפריט המסכים. ממנו מגיעים ל-*Plan* ול-*Application Settings*",
 "מצב הרכב. *Ready To Fly* פירושו שאפשר לבצע Arm",
 "מצב הנהיגה: Manual, Hold או Mission",
 "אישור פעולה: החלק את החץ ימינה או החזק את מקש הרווח",
 "נקודות המשימה שנטענה",
 "הודעה על גרסה חדשה: לחץ *Ok*. אין צורך לעדכן"]));
c.push(H2("מה רואים ב-Forge",{pageBreakBefore:true}),fig('c_ap.jpg',600,'התווית ARDUPILOT IN CONTROL ומצב ההרשאות'),...legend([
 "כתום: ArduPilot מחובר והרכב בלום. ממתין ל-F7 ול-Arm",
 "מצב ההרשאות: *F7 drive* צריך להיות ALLOWED, ו-*armed* צריך להיות yes"]),
 img('label.png',345,90,'התווית ARDUPILOT IS DRIVING'),cap("אחרי F7 ו-Arm התווית הופכת לירוקה, וה-ArduPilot נוהג"));
c.push(...note("ArduPilot נוסע לפי נקודות המשימה בלבד. הוא אינו מזהה מכשולים ואינו עוקף אותם.","w"));
c.push(H2("במהלך הנסיעה"));
c.push(T([3600,W-3600],["רוצה","פעולה"],[
 ["לקחת את ההגה","F6. לחיצה נוספת מחזירה את הרכב ל-ArduPilot"],
 ["לעצור את הרכב","F7. הרכב בולם; לחיצה נוספת מאשרת להמשיך"],
 ["להריץ את המשימה שוב","ב-QGroundControl לעבור ל-Hold ואז ל-Mission"]]));
c.push(H2("תצלום האוויר של עספיא (פעם אחת)",{pageBreakBefore:true}),P("בחבילה יש תצלום אוויר של עספיא, שמעוגן למפה בסימולטור ופועל ללא אינטרנט. ב-QGroundControl לחץ על סמל ה-Q ובחר *Application Settings > Maps*:"));
c.push(...steps("ליד *Import Map Tiles* לחץ *Import*, השאר את *Append to existing sets*, אשר ובחר את `isfiya.qgctiledb` מתיקיית `Docs`.",
 "בשדה *Server URL* שתחת *Custom Map URL* הזן `http://127.0.0.1:18764/{z}/{x}/{y}.png`",
 "בראש המסך, בשדה *Provider* בחר *CustomURL* ובשדה *Type* בחר *Custom*."),fig('e_set.jpg',520,'איור של מסך הגדרות המפה ב-QGroundControl'),cap("איור להמחשה. המספרים תואמים את השלבים; ייתכנו הבדלי עיצוב קלים"));
c.push(gap(80),...note("השדה Server URL חייב להיות מלא כדי שהתצלום יוצג, גם אם אין שרת בכתובת הזאת. מחוץ לשטח עספיא המפה תהיה ריקה; לחזרה למפה רגילה בחר Provider אחר. אם כבר ייבאת גרסה קודמת של התצלום, בחר בייבוא *Replace existing sets* במקום Append."))

c.push(H("5. החיישנים ב-Foxglove (ROS 2)",{pageBreakBefore:true}),P("Forge מפרסם את החיישנים כהודעות ROS 2 תקניות, וגשר מעביר אותן ל-Foxglove. אפשר לפתוח ולסגור את Foxglove בכל רגע, בלי להשפיע על הסימולציה."));
c.push(...steps("הפעל את Forge כש-*ROS 2 OUTPUT* על *ON*, והשק את הסימולציה.",
 "לחץ *FOXGLOVE* ב-Forge. הגשר מופעל ברקע, ו-Foxglove נפתח כשהוא כבר מחובר.",
 "בפעם הראשונה בלבד: בתפריט *Layouts* של Foxglove בחר *Import from file* וטען את `forge_foxglove_layout.json` מתיקיית `Docs`. בפעמים הבאות Foxglove נפתח עם התצוגה האחרונה."));
c.push(H2("חיבור ידני"),P("נדרש רק אם Foxglove כבר פתוח ולא התחבר, או אם רוצים גשר שנשאר פתוח גם אחרי סגירת Forge. הפעל את `Start Foxglove Bridge.bat`, השאר את החלון פתוח, וב-Foxglove בחר *Open connection*:"));
c.push(fig('f_conn.jpg',500,'חלון החיבור של Foxglove'),...legend(["סוג החיבור: *Foxglove WebSocket*","הכתובת: `ws://localhost:8765`","*Open*: התחברות"]));
c.push(H2("התצוגה אחרי החיבור",{pageBreakBefore:true}),fig('g_live.jpg',620,'תצוגת Foxglove מחוברת ל-Forge'),...legend([
 "הערוצים. קצב ב-Hz ליד ערוץ פירושו שמגיעים נתונים",
 "ענן הנקודות של ה-LiDAR והרכב במרכז",
 "מיקום הרכב על המפה. בפעם הראשונה לחץ על + כדי להתקרב",
 "הנתונים הגולמיים של הערוץ שנבחר",
 "תפריט התצוגות (Layouts). כאן מייבאים את התצוגה של Forge"]));
c.push(T([2300,3300,W-5600],["ערוץ","סוג ההודעה","תוכן"],[
 ["/lidar/points","sensor_msgs/PointCloud2","ענן נקודות, הודעה אחת לכל סריקה"],
 ["/imu/data","sensor_msgs/Imu","כיוון, מהירות זוויתית ותאוצה, 100Hz"],
 ["/gps/fix","sensor_msgs/NavSatFix","קו רוחב, קו אורך וגובה"],
 ["/tf","tf2_msgs/TFMessage","מיקום הרכב והחיישנים"]]),gap());
c.push(...note("הודעת שגיאה על /wheel_odom צפויה: הערוץ משתמש בסוג הודעה ייחודי ל-Forge, ורק הוא אינו מוצג."));

c.push(H("6. ה-LiDAR ב-VeloView",{pageBreakBefore:true}),P("Forge משדר את ה-LiDAR גם בפורמט החבילות של Velodyne VLS-128 (Alpha Prime), כך שהכלי של יצרן החיישן מציג אותו כאילו היה חיישן אמיתי. אין צורך ב-ROS 2 או בגשר."));
c.push(...steps("הפעל את Forge והשק את הסימולציה.",
 "לחץ *VELOVIEW* ב-Forge. VeloView נפתח ישר על השידור החי, עם הכיול של Forge."));
c.push(fig('h_velo.jpg',330,'VeloView מציג את ה-LiDAR של Forge'),...legend([
 "השידור פעיל: פורט 2368, חיישן VLS-128",
 "*Sensor Stream*: פתיחת השידור ידנית"]));
c.push(...note("החיישן בסימולטור מכסה 120° לפנים ו-20° מעל ומתחת לאופק, ולכן התמונה מכסה חלק מהמעגל בלבד."));
c.push(H2("פתיחה ידנית"),P("ב-VeloView בחר *File > Open > Sensor Stream*. ברשימת הכיולים הוסף ובחר את `Forge_LiDAR_VeloView.xml` מתיקיית `Docs`, ודא שפורט ה-LiDAR הוא 2368, ולחץ *OK*. כיול אחר מהרשימה יציג גבהים ומרחקים שגויים."));

c.push(H("7. הכל יחד",{pageBreakBefore:true}),P("כל הכלים יכולים לפעול במקביל על אותו מחשב. כך הם מחוברים:"),fig('i_flow.png',560,'תרשים החיבורים בין Forge לכלים'),P("סדר מומלץ:"));
c.push(...steps("`Start Forge.bat`, עם ARDUPILOT על *QGC* ועם ROS 2 OUTPUT על *ON*.","ב-Forge, אחרי ההשקה: *FOXGLOVE* ו-*VELOVIEW*.","ב-QGroundControl: Arm. ב-Forge: F7. ב-QGroundControl: Start Mission."));
c.push(H2("סיום"));
c.push(P("סגור את VeloView ואת Foxglove, ולבסוף את Forge. Forge סוגר בעצמו את ArduRover ואת הגשר שהפעיל. את QGroundControl סוגרים ידנית."));

c.push(H("8. פתרון תקלות"));
c.push(T([3500,W-3500],["מה רואים","מה לעשות"],[
 ["ההשקה נכשלת והמסך נשאר פתוח","עותק אחר של Forge פועל ותופס את פורט 7777. לסגור אותו ולנסות שוב"],
 ["חסר קובץ VCRUNTIME140.dll או MSVCP140.dll","להתקין את Visual C++ Redistributable של Microsoft: [https://aka.ms/vs/17/release/vc_redist.x64.exe]"],
 ["QGroundControl לא מתחבר","Mission Planner פתוח ותופס את פורט 14550. לסגור אותו ולהפעיל מחדש את QGroundControl"],
 ["MAV_CMD_DO_SET_MODE command failed","לא נטענה משימה. לחזור לטעינת המשימה בפרק 4"],
 ["הרכב לא זז במשימה","נדרשים גם F7 ב-Forge וגם Arm ב-QGroundControl"],
 ["המקלדת לא מגיבה","אם ArduPilot שולט ברכב, F6 מעביר את השליטה אליך. אחרת, להתניע בלחיצה ארוכה על Alt"],
 ["התווית PAUSED","תקלת תקשורת עם ArduPilot. ללחוץ על *Resume*"],
 ["הלחצן מציג INSTALL FOXGLOVE","Foxglove אינו מותקן. דף ההורדה נפתח; להתקין לפי פרק 2"],
 ["הלחצן מציג ROS 2 OUTPUT IS OFF","לסגור את ההרצה ולהשיק מחדש עם ROS 2 OUTPUT על ON"],
 ["הלחצן מציג ALREADY OPEN","VeloView כבר פתוח. לסגור אותו וללחוץ שוב"],
 ["Foxglove מחובר, אבל אין נתונים","לוודא ש-ROS 2 OUTPUT על ON והסימולציה הושקה. אם שונה, להשיק מחדש"],
 ["הגשר מודיע שהוא כבר פועל","יש חלון גשר פתוח אחר. אין צורך בנוסף, אפשר להתחבר"],
 ["אין רקע מפה ב-QGroundControl","לוודא שהתצלום יובא וששלוש ההגדרות בסוף פרק 4 נכונות. הנסיעה עובדת גם בלי הרקע"],
 ["אין רקע מפה ב-Foxglove","אין חיבור לאינטרנט. מיקום הרכב עדיין נכון"],
 ["VeloView ריק","לוודא שהסימולציה הושקה, שהפורט הוא 2368 ושחומת האש אושרה. תוכנה אחרת שמאזינה לפורט תחסום אותו"],
 ["קצב תמונות נמוך","לכבות את Record sensor data, להקטין את החלון ולסגור כלים שאינם בשימוש"]]),gap(200));
c.push(H2("פורטים"),P("כל התקשורת מקומית, בתוך המחשב."));
c.push(T([2300,W-2300],["פורט","שימוש"],[
 ["UDP 7777","Forge: חיבור בין Host, Client ו-Viewer"],["UDP 9002","Forge אל ArduPilot"],["TCP 5760","ArduPilot אל Mission Planner"],["UDP 14550","ArduPilot אל QGroundControl"],["TCP 8765","הגשר אל Foxglove"],["UDP 2368","LiDAR אל VeloView"]]),gap(200));
c.push(H2("קבצים שכדאי להכיר"));
c.push(T([4900,W-4900],["מיקום","תוכן"],[
 ["`Forge\\SensorsOutput`","ההקלטות, תיקייה לכל הרצה"],
 ["`Forge\\config.json`","קצבי פיזיקה ו-ArduPilot, וברירת המחדל של ROS 2"],
 ["`Docs\\Forge.ai_Operator_Guide_he.docx`","מדריך המפעיל המלא: כל המסכים והמקשים"],
 ["`Docs\\NOTICE.txt`","רישיונות ומקורות של תוכנות צד שלישי"]]));

const hs=(sz,b,a)=>({run:{font:F,size:sz,bold:true},paragraph:{spacing:{before:b,after:a},keepNext:true}});
const doc=new Document({creator:"REYY",title:"Forge.ai - מדריך התקנה והרצה",
 styles:{default:{document:{run:{font:F,size:21}},heading1:hs(30,360,160),heading2:hs(24,200,100)}},
 numbering:{config:[{reference:"s",levels:[{level:0,format:LevelFormat.DECIMAL,text:"%1.",alignment:AlignmentType.LEFT,style:{run:{font:F,bold:true,color:BLUE,size:22},paragraph:{indent:{left:480,hanging:480}}}}]}]},
 sections:[{properties:{page:{size:{width:11906,height:16838},margin:{top:1134,bottom:1134,left:1134,right:1134}}},
 footers:{default:new Footer({children:[new Paragraph({bidirectional:true,alignment:AlignmentType.CENTER,children:[...R("Forge.ai "+VERSION+" · מדריך התקנה והרצה · ",{size:17,sizeComplexScript:17,color:GREY}),new TextRun({children:[PageNumber.CURRENT],font:F,size:17,sizeComplexScript:17,color:GREY})]})]})},children:c}]});
Packer.toBuffer(doc).then(b=>fs.writeFileSync('g.docx',b));
