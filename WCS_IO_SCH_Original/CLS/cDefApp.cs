using System;
using System.Collections.Generic;
using System.Text;
using System.Data.OleDb;
using System.Threading;
using Microsoft.VisualBasic;

namespace TSK_COMM_IOSCH
{
    public class cDefApp
    {
        public static OleDbConnection GM_DB_CN = null;          // @.DB연결 객체[OracleConnection]
        public const string GM_ENV_INI = "./ENV_IOSCH.INI";    // @.INI 파일경로

        // @@.W/C 접속정보
        public static string GM_DB_PROVIDER = "";
        public static string GM_DB_ALIAS = "";
        public static string GM_DB_USERID = "";
        public static string GM_DB_PASSWORD = "";

        //(post)접속정보
        public static string GM_PDB_IP = "";
        public static string GM_PDB_DATABASE = "";
        public static string GM_PDB_PORT = "";
        public static string GM_PDB_USER = "";
        public static string GM_PDB_USER_PW = "";

        //LOG파일 접속정보
        public static string GM_LOG_PATH = "";
        public static string GM_FILENAME = "";

        //LOG DEL 파일 접속정보
        public static string GM_LOG_DEL_YEAR = "0";
        public static string GM_LOG_DEL_MONTH = "0";
        public static string GM_LOG_DEL_DAY = "0";
        public static string GM_LOG_DEL_HOUR = "0";
        public static string GM_LOG_DEL_MINUTE = "0";
        public static string GM_LOG_DEL_SECOND = "0";
        public static string GM_LOG_DEL_ADDVALUE = "0";
        public static string GM_LOG_DEL_ADDTYPE = "MINUTE";

        /*
         * 1층 출고 : 결정대가 비어야 대기대에서 출발시킬지 (추가 제한)
         *
         *   기본은 끔(false)이다. 즉 결정대 상태를 보지 않고 내보낸다.
         *
         *   대기대는 크레인 출고 H/S 바로 다음 트랙이다. 여기서 출발할지는
         *   그 자리의 조건(재하 / 출발 준비 / 자동 / 무에러)으로 정할 일이지,
         *   한참 떨어진 도착지(결정대)가 비었는지로 정할 일이 아니다.
         *   도착지를 보고 붙잡아 두면 대기대가 안 비고, 그러면 크레인이
         *   출고 H/S 를 못 비워 다음 출고를 시작하지 못한다.
         *   비싼 설비인 크레인을 컨베이어 사정으로 세우는 셈이다.
         *
         *   루프에 화물이 몇 대까지 도느냐는 이미 1층 출고 유량 제한이 맡는다.
         *   (EQP_MST CV_RET_CNT 합계 vs DEL_HIS_SETTING '1f_ret_rimit')
         *   그것이 제대로 된 제어이고, 결정대 검사는 그 위에 덧댄 것이었다.
         *   결정대 앞에 줄이 서는 것은 컨베이어가 알아서 할 일이다.
         *
         *   그래도 현장에서 결정대 앞에 줄 서는 것을 원치 않으면 켤 수 있게 남겼다.
         *   켜면 결정대(작업대 171 = 트랙 232)가 비고 그리로 가는 화물이 없을 때만
         *   출발시킨다.
         *
         *   메인 폼의 체크박스로 켜고 끄며, ENV_IOSCH.INI [1F_RET] DECIDE_WAIT 에 남는다.
         */
        public static bool GM_RET_DECIDE_WAIT = false;

        /*
         * 1층 출고 : 트랙 204 유량 제한 제외 (ENV_IOSCH.INI [1F_RET] EXCLUDE_204)
         *
         *   204(중간 도착대 #1, 스테이션 151)는 물리적으로 204 -> 233 -> 205 -> 206 으로 이어져
         *   출고 루프(결정대 232)를 거치지 않는다. 켜면 204 의 화물은 유량 제한에 걸리지 않고
         *   유량 집계(출발 트랙 중 목적지 171 / 2004 의 목적지 105)에서도 빠진다.
         *   메인 폼 체크박스로 켜고 끄며 기본은 끔이다.
         */
        public static bool GM_RET_EXCLUDE_204 = false;

        /*
         * 출고 H/S 조건 제외 (ENV_IOSCH.INI [SC] RET_SKIP_HS)
         *
         *   켬 : 크레인에 출고를 지시할 때 출고 H/S(컨베이어) 쪽 조건 - 비어 있음 / 작업번호 없음 /
         *        자동 / 오류 없음 / 정지 아님 - 을 보지 않는다. 크레인 자신의 준비 상태만 본다.
         *        H/S 센서가 믿을 수 없거나 CV 통신이 끊긴 채 크레인만 돌려 볼 때 쓴다.
         *   끔(기본) : 원본 ECS 와 같이 출고 H/S 가 비어 있어야 지시한다.
         */
        public static bool GM_RET_SKIP_HS = false;

        // @.출고 H/S 조건을 기존 ECS 와 같이 본다 (PLC 의 출고 H/S 준비 신호 + 앞 화물 출발 여부). ENV_IOSCH.INI [SC] RET_HS_LEGACY, 기본 Y. (2026-11-25)
        //   N 이면 전처럼 H/S 의 화물 센서 / 작업번호가 빌 때까지 기다린다.
        public static bool GM_RET_HS_LEGACY = true;

        /*
         * 크레인 자동 에러 해제 (ENV_IOSCH.INI [SC] AUTO_RESET)
         *   켬 : 크레인 오류코드(ERR_CODE_RD)가 0 이 아니면 5초마다 ERROR RESET(CMD_RQ_ID='RESET') 을 지시한다.
         *        오류가 풀리면(0000) 더 지시하지 않는다. 오류가 아닐 때는 아무것도 하지 않는다.
         */
        public static bool GM_SC_AUTO_RESET = false;

        /*
         * 크레인 자동 ACTIVE (ENV_IOSCH.INI [SC] AUTO_ACTIVE)
         *   켬 : 크레인 기동 상태(ACTIVE_MODE_RD)가 ACTIVE(1) 가 아니면(STOP) 5초마다 ACTIVE(CMD_RQ_ID='ACTIVE') 를 지시한다.
         *        ACTIVE 가 되면 더 지시하지 않는다. 이미 ACTIVE 일 때는 아무것도 하지 않는다.
         */
        public static bool GM_SC_AUTO_ACTIVE = false;

        /*
         * 크레인 입고/출고 교대 (ENV_IOSCH.INI [SC] DISPATCH_ALT, 기본 Y) (2026-11-22)
         *   구 ECS(CSc::InvokeCheck)처럼 호기마다 "직전에 입고였으면 출고를 먼저, 출고였으면 입고를 먼저" 지시하고,
         *   입고는 1층(RANK_1)/3층(RANK_3), 출고는 1층(RANK_2)/3층(RANK_4) 을 번갈아 먼저 본다.
         *   차례가 아닌 쪽은 더 앞선 후보에 "지금 지시할 일감이 실제로 있을 때만" 양보하고, 없으면 바로 지시한다. (시간을 정해 기다리지 않는다)
         *   N 이면 예전처럼 층 스레드가 각자 먼저 걸리는 대로 지시한다.
         */
        public static bool GM_SC_ALTERNATE = true;
        public static bool GM_SC_ALT_LOG = false;   // INI [SC] DISPATCH_LOG (IoTurn.log)
        /*
         * 랙투랙은 맨 뒤 (ENV_IOSCH.INI [SC] R2R_LAST, 기본 Y) (2026-11-30)
         *   기존 ECS(CSc::InvokeCheck)는 크레인이 비면 출고 / 입고를 먼저 시도하고, 둘 다 낼 것이 없을 때만 랙투랙을 낸다.
         *   Y : 그 호기에 지금 지시할 수 있는 입고 / 출고가 있으면 랙투랙을 내지 않는다.
         *   N : 전처럼 크레인이 받을 수 있으면 바로 낸다.
         */
        public static bool GM_R2R_LAST = true;

        // @@.응용프로그램 타임아웃 설정
        public static int GM_COMM_SND_TIME_OUT = 500;
        public static int GM_COMM_RCV_TIME_OUT = 500;

        // @@.통신포트별 통신 설정 정보
        public static string GM_COMM1_PLCNO = "001";
        public static string GM_COMM1_IP = "127.0.0.1";
        public static int GM_COMM1_PORT = 3001;
        public static int GM_COMM1_START_ADDRESS = 3001;
        public static int GM_COMM1_BARCODE_ADDRESS = 3001;
        public static int GM_COMM1_FROM_TRACK = 3001;
        public static int GM_COMM1_TO_TRACK = 3001;

        public static string GM_COMM2_PLCNO = "002";
        public static string GM_COMM2_IP = "127.0.0.1";
        public static int GM_COMM2_PORT = 3002;
        public static int GM_COMM2_START_ADDRESS = 3001;
        public static int GM_COMM2_BARCODE_ADDRESS = 3001;
        public static int GM_COMM2_FROM_TRACK = 3001;
        public static int GM_COMM2_TO_TRACK = 3001;

        public static string GM_COMM3_PLCNO = "003";
        public static string GM_COMM3_IP = "127.0.0.1";
        public static int GM_COMM3_PORT = 3003;
        public static int GM_COMM3_START_ADDRESS = 3001;
        public static int GM_COMM3_BARCODE_ADDRESS = 3001;
        public static int GM_COMM3_FROM_TRACK = 3001;
        public static int GM_COMM3_TO_TRACK = 3001;

        public static Queue<LogParam>[] m_LogQ = new Queue<LogParam>[200];


        // @@.Application 전역 상태 관리 변수 정의
        public static bool  GM_STAT_MAIN = false;  // @.전체 시스템 운전 상태[운전 시스템이 운전 되면 전체 운전!]
        public static bool GM_RE_START = false;

        public static bool GM_SND_MES = false;  // @.전체 시스템 운전 상태[운전 시스템이 운전 되면 전체 운전!]


        // @@.구분자
        public const string cSPA = ";";

        public static string mStrLogTypeCv = "CV";

        //로그 삭제
        public static string mStrLogTypeDel = "LOGDelete";

        //RP 재처리
        public static string mStrLogTypeRpOut = "RPOUT";

        // @@.통신처리작업정보체
        public struct stutComProc
        {
            public bool    bMakeTgmSnd;     // @.송신Tgm작성
            public bool    bSndTgm;         // @.Tgm송신
            public bool    bRcvTgm;         // @.Tgm수신
            public int     nChkTgm;         // @.수신Tgm체크
            public bool    bDBProc;         // @.DB처리
            public string  sProcMsg;        // @.처리메세지

            public void init()
            {                               // @.정보체 멤버변수 초기화
                this.bMakeTgmSnd = false;   // @.송신Tgm작성
                this.bSndTgm = false;       // @.Tgm송신
                this.bRcvTgm = false;       // @.Tgm수신
                this.nChkTgm = 99;          // @.수신Tgm체크
                this.bDBProc = false;       // @.DB처리
                this.sProcMsg = "";         // @.처리메세지
            }
        }

        /*
         * @@.CV_DATA.STN_KIND 비트
         *
         *   한 트랙이 여러 역할을 겸할 수 있어 비트로 겹쳐 쓴다.
         *   51(0b0110011) = 입출고대 처럼 여러 비트가 같이 선다.
         *
         *   도착대(ARV)는 이번에 새로 뺀 것이다. 예전에는 IsValidStartStation 이
         *   (STN_KIND & 0x03) 을 도착대라고 읽었는데, 그건 "입고대이거나 출고대" 라는
         *   뜻이지 도착대라는 뜻이 아니었다. 실제 도착대(예: 1F Size Checker)는
         *   EcsDefine.xml 에 ArvStation 으로 따로 정의돼 있다.
         *
         *   도착대는 출고대와 같은 준비신호(RET_READY_RD)를 쓴다.
         *   WCS Client 도 ArvStation 을 RetStation 과 같은 칸에서 처리한다.
         *   (ClientNSim/Ecs/TrackInfo.cpp 의 enStatusArvSTReady)
         */
        public const int STN_KIND_STO    = 0x01;    // 입고대
        /*
         * 출발 + 도착을 같이 하는 3층 작업대 (원본 ECS CLib::IsStartNDestStation 중 3층 피킹대 / 사이즈체크)
         *   이 작업대는 PLC 푸시버튼(입고대 준비 신호)으로만 출발한다. (CV_STO_START_PLC 참고)
         */
        /*
         * 3층 팔레트 매거진 (스테이션 207) : 입고대 준비 신호가 켜지고 작업번호 0 일 때 출발한다. 화물 센서는 보지 않는다.
         */
        public const string START_PM_STN_SQL = "'207'";
        public const string START_N_DEST_STN_SQL = "'200','201','202','203','205','206','208','209','212','213','214','215'";
        public const int STN_KIND_RET    = 0x02;    // 출고대
        public const int STN_KIND_SC_IN  = 0x04;    // SC 입고 H/S
        public const int STN_KIND_SC_OUT = 0x08;    // SC 출고 H/S
        public const int STN_KIND_RTV_DEP = 0x10;   // RTV 출발
        public const int STN_KIND_RTV_ARV = 0x20;   // RTV 도착
        public const int STN_KIND_ARV    = 0x40;    // 도착대 (RET_READY_RD 를 본다)

        // @@.DB Err 정의
        public const int DB_ERR = -1;      // @.DB 오류
        public const int DB_LOCK = -2;     // @.DB 오류로 DB Lock
        public const int DB_DUP = -3;      // @.DB 오류로 중복 데이터

        // @@.enum 정의
        public enum eComSts { ComNor = 0, ComErr = 1 };                    // @.통신상태
        // @.유량(1F) / 매거진(3F)을 별도 탭으로 분리할지 (ENV_IOSCH.INI [SCH] SPLIT_TABS, 기본 Y). N 이면 기존대로 각 층 탭에만 표현한다.
        public static bool GM_SPLIT_TABS = true;
        // @.이음새 탭/스레드를 쓰는지 (SPLIT_TABS=Y 이고 USE_SEAM=Y). 아니면 이음새 로그를 각 층 탭에 그대로 남긴다.
        public static bool GM_USE_SEAM = false;

        public enum eLogMsgType { MSG_NOR = 0, MSG_IMP = 1, MSG_ERR = 2, MSG_BLUE = 3, MSG_ORANGE = 4 }; // @.eLogMsgType[0:일반, 1:중요, 2:오류, 3:하늘색(유량 제한 해제), 4:주황(유량 제한)]

        public enum eThGbn
        {
            R_GR01 = 0,
            CV_GR01 = 1, CV_GR02 = 2, CV_GR03 = 3, CV_GR04 = 4, CV_GR05 = 5,
            CV_GR06 = 6, CV_GR07 = 7, CV_GR08 = 8, CV_GR09 = 9, CV_GR10 = 10,
            CV_GR11 = 11, CV_GR12 = 12, CV_GR13 = 13, CV_GR14 = 14, CV_GR15 = 15,
            SC_GR22 = 22,
            // @.통합판 : 층별 스케줄러 스레드 3개
            SCH_GR01 = 50,      // 1층(1F)
            SCH_GR02 = 51,      // 3층(3F)
            SCH_GR03 = 52,      // BOX
            SCH_GR04 = 53,      // LOG삭제 (오래된 로그 삭제)
            SCH_GR05 = 54,      // 유량(1F) (1층 출고 유량 모니터)
            SCH_GR06 = 55,      // 매거진(3F) (팔레트 매거진 207 작업 흐름 기록)
            SCH_GR07 = 56       // 이음새 (구↔신 라인 이음새 데이터 복사/삭제, 1F·3F 공통)
        };  // @.eThGbn[0 ,1:CV, 2:RTV, 3:SC, 4:SCH]


        // 입고가능 (10 = 화학품, 20 = 완제품), 출고 (30 = 화학품, 40 = 완제품)
        public enum eWHTYP { KET_WH01 = 10, KET_WH02 = 20 };  // @.WH_TYP
        //public enum eJOBTYP { Sto = 1, Ret = 2, Move = 3, RtoR = 4, Aisle2Aisle = 5, RackSto = 6, OtherRet = 7, FireRet = 8, RackRet = 9, RtvRet = 12 };  // @.입고 구분
        public enum eJOBTYP
        {
            Sto = 1, Ret = 2, PRet = 3, RtoR = 4, Aisle2Aisle = 5, Move = 6, OtherRet = 7, FireRet = 8, RackRet = 9,// RackSto = 10, RtvRet = 12, //이정민 주석
            ManualMove = 10, ManualSto = 11, ManualRet = 12, ManualPickingRet = 13, ManualRtoR = 14, ManualRackMove = 15,
            DupicateSto = 20
        };  // @.입고 출고

        public enum eTRACK_NM { ASSEM01 = 1264, ASSEM02 = 1064, ASSEM0102 = 15051, MGDP = 9999, MGDPComp = 9998 };
        // 291 완제품:0, 상온1:1, 상온2:2, 상온3:3, 고온1:4, 고온2:5, 고온3:6, 냉동1:7, 냉동2:8, 냉동3:9
        public enum eAGINGTYP
        {
            AING_CNT = 1,
            AGING_1G = 9
        };

        // @@.Structure 정의
        public struct stutLogMsgInfo
        {
            public string Time;
            public string ID;
            public string MsgTyp;
            public string Com;
            public string File;         // 이 로그를 남긴 소스 파일 이름
            public string Func;         // 이 로그를 남긴 함수 이름
            public string Msg;
            public string Tgm;
            public void init()
            {
                this.Time   = "";
                this.ID     = "";
                this.MsgTyp = "";
                this.Com    = "";
                this.File   = "";
                this.Func   = "";
                this.Msg    = "";
                this.Tgm    = "";
            }
        }

        // @@.Structure 정의
        public struct stutAging
        {
            public string Time;
            public string ID;
            public string MsgTyp;
            public string Com;
            public string Msg;
            public string Tgm;
            public void init()
            {
                this.Time   = "";
                this.ID     = "";
                this.MsgTyp = "";
                this.Com    = "";
                this.Msg    = "";
                this.Tgm    = "";
            }
        }

        public const string CRLF = ControlChars.CrLf; // @.줄바꿈[vbCrLf]
        public const byte   STX  = 0x2;
        public const byte   ETX  = 0x3;
        public char GM_STR_STX = Convert.ToChar(2);
        public char GM_STR_ETX = Convert.ToChar(3);
    }
}
