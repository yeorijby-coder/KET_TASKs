// 작성자   : WCS Scheduler
// 통합판   : WCS_IO_SCH_Original 의 BOX(BOX) 담당 스케줄러 스레드
// 작성일   : 2026-06-23 (2026-06-27 기존 JOB_MST 스키마 통합)
// 수정일   : 2026-07-09 KET(한국단자) 1층(1F) 자동운전 로직 추가
//            - 레거시 ECS(EcsSv) 의 1층 입고/출고 흐름 포팅 (PrepareNewJobs 영역 주석 참조)
//            - HOST 신규작업('99') 접수 → S/C·홈스탠드 결정 → CV↔SC  체이닝
//            - 입고: 99→11→15→19(핸드오프)→21→25→29 / 출고: 99→21→25→29(핸드오프)→11→15→19
//              (2026-07-10 대기 상태 10/20 제거 - '99' 또는 직전  완료 상태가 대기 역할)
//            - 토폴로지는 SC_HS_DEF(홈스탠드) / DEST_POS_DEF(공용 출고대 그룹·RET_CNT) 데이터 주도
//
//  ※ 이번 현장 구성 (단순 반송):
//     - MES/CEID 통신 없음, CELL(로케이션) 관리 없음, 바코드/공파레트 없음
//     - JOB(작업)은 외부/상위 시스템이 JOB_MST 에 직접 INSERT 하며,
//       START_POS / DEST_POS 가 이미 채워져 들어온다. (스케줄러는 작업을 생성하지 않는다)
//     - 따라서 본 스케줄러는 "JOB_MST 의 구동대기 작업 + 유휴 설비 → 설비 명령 지시
//       + 완료 감지 + 상태 변경" 만 담당한다.
//
//  ※ DB : PostgreSQL (방언은 DbLang 사용). 파라미터는 :PARAM, 날짜는 DbLang.SYSDATE(NOW()).
//  ※ 사용 테이블 : JOB_MST(작업), CV_DATA(컨베이어), SC_DATA(스태커크레인)
//     (KET 현장은 RTV/RGV 미설치 - 관련 처리 2026-07-10 전체 제거)
//     - 설비 상태는 _RD(PLC→DB readback) 컬럼, 명령은 _OD(DB→PLC) 컬럼 + OD_RQ_YN 플래그로 핸드셰이크.
//     - OD_RQ_YN='N' = 유휴(명령 수신 가능), 명령 지시 시 _OD 채우고 OD_RQ_YN='Y'.
//       (PLC↔DB 게이트웨이가 명령 반영 후 OD_RQ_YN 을 'N'으로 되돌린다)
//
//  ※ 기존 설비 스레드 cThread_CV / cThread_SC / cThread_R 의 SQL 패턴을 인용하여 작성.
//     (해당 스레드는 현장 구성에서 빌드 제외 - DB 구조 참고용으로만 보존)

using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Data;
using NpgsqlTypes;
using Samoh_Lib;

namespace TSK_COMM_IOSCH
{
    /// <summary>
    /// KET 물류창고 자동 반송 Scheduler Thread (JOB_MST 스키마)
    /// - C/V 구동 : 입고대/출고대 팔레트 + 구동대기 작업(JOB_STATUS='99') → CV 명령 지시
    /// - S/C 반송 : 구동대기 작업(JOB_STATUS='20') + 유휴 S/C → 이송 명령 지시
    /// </summary>
    public class cThread_SCH_BOX : IOSchDB
    {
        #region 변수 선언
        // ※ m_nId / m_Thread / m_Main / callPsMsgView 는 기반 클래스(IOSchDB)의 필드를 그대로 사용한다.
        //    (2026-07-11 수정 : 파생 클래스에 동일 이름 필드를 중복 선언하면 SYS_MAIN 이 세팅한
        //     델리게이트가 파생 필드에만 들어가고, IOSchDB 쪽 함수(MakeMsg_Error_NoLog 등)는
        //     여전히 null 인 기반 필드를 참조하여 NullReferenceException 발생 → 중복 선언 제거)
        private bool     m_Open;
        public  bool     IsOpen       { get { return m_Open; } set { m_Open = value; } }

        /*
         * 수동 중지 지시.
         *
         *   화면의 스레드 상태 표시를 눌러 "스레드 중지" 를 고르면 참이 된다.
         *   - 스레드 본체(Thread_Doing)는 이 플래그를 보고 루프를 빠져나와 종료한다.
         *   - 메인폼의 Thread_Tick 은 이 플래그가 선 스레드를 재기동하지 않는다.
         *   UI 스레드가 쓰고 스케줄러 스레드가 읽으므로 volatile 로 가시성을 보장한다.
         */
        public volatile bool m_bManualStop = false;
        public  string   m_strLogName = "";

        #endregion

        #region 상수 정의
        // 창고 구분 : cDefApp.eWHTYP.SKI_WH01 = 10




        #endregion

        #region 생성자
        public cThread_SCH_BOX(int Id)
        {
            m_nId = Id;

            // @.P-BOX 는 WMS 가 따로 관리한다. 설비가 WH_TYP 20 으로 떨어져 있다.
            //   1F / 3F 스레드는 그대로 10 이다.
            SCH_WH_TYP = ((int)cDefApp.eWHTYP.KET_WH02).ToString();
        }
        #endregion

        // ※ 메시지 출력 헬퍼(MakeMsg / MakeMsg_Error / MakeMsg_Imp / MakeMsg_Error_NoLog)는
        //    기반 클래스(IOSchDB)의 공용 구현을 사용한다. (중복 선언 제거 - CS0108 숨김 경고 해소)

        // ─────────────────────────────────────────────────────────────────
        // 메인 Thread 루프 (200ms 폴링)
        // ─────────────────────────────────────────────────────────────────
        #region 지시 전용 스레드
        /*
         * @.WMS 지시 -> 설비 구동까지의 지연을 줄이려고 "지시를 내는 함수"만 따로 0.05초 주기로 돈다. (2026-11-08)
         *   전에는 메인 바퀴(함수 20여 개 + 함수마다 10ms + 바퀴 200ms)를 한 번 돌아야 접수(99)->지시(20->21)가 이어졌다.
         *   여기서 도는 것 : JobAccept, StartInvokeCheck4, StoHsCheck4, RetCmdCheck4, RackToRackCheck4
         *   나머지(도착 검사, 완료, 출고 H/S, 청소 등)는 메인 바퀴에 그대로 둔다. 같은 함수가 두 곳에서 돌지 않게 메인에서는 뺐다.
         *   자기 DB 연결을 쓴다.
         */
        protected override IOSchDB CreateWorker() { return new cThread_SCH_BOX(m_nId); }

        protected override SchFunc[] CmdFuncs()
        {
            return new SchFunc[] { JobAccept, StartInvokeCheck4, StoHsCheck4, RetCmdCheck4, RackToRackCheck4 };
        }
        #endregion

        #region 도착 검사 전용 스레드
        /*
         * @.도착 검사(상태 11 -> 19)를 메인 바퀴에서 빼서 0.05초 주기로 도는 전용 스레드로 옮겼다. (2026-11-09)
         *   메인 바퀴가 부하가 걸리면 1초 남짓 걸려, 도착 신호를 보고도 한 바퀴를 더 기다렸다. (1F 는 전부터 이렇게 돈다)
         *   여기서 도는 것 : ArrivedCheck4
         *   자기 DB 연결을 쓴다. 메인에서는 이 함수들을 뺐다.
         */
        protected override SchFunc[] ArvFuncs()
        {
            return new SchFunc[] { ArrivedCheck4 };
        }
        #endregion

        #region Thread_Doing
        public void Thread_Doing(object value)
        {
            // DB 연결이 성공할 때까지 재시도 (연결 전에 처리 메서드가 호출되지 않도록)
            while (!IsDBOpen)
            {
                // @.DB 연결을 기다리는 중에도 중지 지시에 반응한다.
                if (m_bManualStop) { MakeMsg("[SCH] 중지 지시로 스레드를 종료합니다."); m_Thread = null; return; }

                try
                {
                    if (DBOpen())
                    {
                        MakeMsg("[SCH] DB Open 완료 - Scheduler 시작 (JOB_MST 스키마)");
                        break;
                    }
                    else
                    {
                        MakeMsg_Error("[SCH] DB Open 실패 - 5초 후 재시도");
                    }
                }
                catch (Exception ex)
                {
                    MakeMsg_Error("[SCH] DB Open 오류 - 5초 후 재시도: " + ex.Message);
                }
                Thread.Sleep(5000);
            }

            StartCmdWorker();   // 지시 전용 스레드
            StartArvWorker();   // 도착 검사 전용 스레드

            while (!m_bManualStop)
            {
                Thread.Sleep(200);

                // _pBdb null 안전 확인
                //  연결이 끊긴 것을 못 보면 "전송 연결에 데이터를 쓸 수 없습니다" 만 계속 나온다.
                //  null 만 보지 말고 실제 연결 상태를 본다.
                if (!IsDbAlive())
                {
                    if (!DBReopen()) Thread.Sleep(3000);
                    continue;
                }

                try
                {
                    // ── 3층(3F) 처리 : ECS *4 함수 포팅 (구라인 PLC 03 / 신라인 PLC 06)

                    RunSchFunc(RetInvokeCheck4);        // 3F BOX 라인 출고HS → 픽킹대 지시

                    // ── 크레인(SC) : 레거시 CSc::StoreRoutine(RANK_1) / RetrieveRoutine(RANK_2)
                    RunSchFunc(ScCompleteCheck4);       // 크레인 작업 완료 -> 29
                    RunSchFunc(ScOrderRejectCheck);     // SC reject -> job back (2026-12-08)
                    /*
                     * @.출고 H/S 쓰기 지연 줄이기 (2026-10-16)
                     *   크레인 완료(29)를 본 바로 그 주기에 출고 H/S 목적지 쓰기까지 낸다.
                     *   전에는 다음 주기(200ms 뒤)의 CHECK_CV_RETHS / RetInvokeCheck4 가 냈다.
                     *   현장에서 크레인 완료 -> PLC 쓰기까지 1~2초 걸리던 것을 줄인다.
                     */
                    if (!CHECK_CV_RETHS(SCH_WH_TYP, m_nId.ToString(), ref strRTN_MSG))
                    {
                        if (strRTN_MSG != "") { MakeMsg_Error_NoLog(strRTN_MSG); SetErrorMsg(strRTN_MSG); }
                    }
                    else if (strRTN_MSG != "") { MakeMsg(strRTN_MSG); }
                    RunSchFunc(RetInvokeCheck4);        // 출고 H/S -> 픽킹대 지시 (완료 직후 한 번 더)
                    RunSchFunc(DeleteDataStnCheck4);    // 삭제 작업대(251/207) 보조 청소


                }
                catch (Exception ex)
                {
                    MakeMsg_Error("[SCH] 처리 오류: " + ex.Message);
                    // DB 연결 끊김 가능성 → 재연결 시도
                    try
                    {
                        if (_pConObj == null ||
                            _pConObj.State != System.Data.ConnectionState.Open)
                        {
                            IsDBOpen = false;
                            DBOpen();
                        }
                    }
                    catch { }
                }
            }
        
            // @.중지 지시로 루프를 빠져나온 경우의 정리.
            //   m_Thread 를 비워야 메인폼이 "중지됨" 으로 인식하고,
            //   시작 지시가 오면 새 스레드를 만들 수 있다.
            StopCmdWorker();
            StopArvWorker();
            MakeMsg("[SCH] 중지 지시로 스레드를 종료했습니다.");
            IsOpen = false;
            m_Thread = null;
}
        #endregion

        #region 기존 함수들





        #endregion

        // ─────────────────────────────────────────────────────────────────
        // 3층(3F) 함수들 - 레거시 ECS(EcsSv Cv.cpp) 의 *3/*6 함수 포팅 (2026-07-12)
        //   3층 CV PLC : 03(구라인, 트랙 3xx) / 06(신라인, 트랙 6xx)
        //   ECS 활성 함수 : RetInvokeCheck3/6(출고HS→픽킹), MovingTrackCheckPlc3/6(레인 진입 제한)
        //   ECS 비활성 클론 : StartInvokeCheck3/6, ArrivedCheck3/6, Copy/DeleteTrackData3/6
        //     (ECS 에서는 공통 함수가 전 PLC 를 처리 - 여기서는 PLC 한정 버전으로 동작 일치 구현)
        //   레거시 트랙(3xxx/6xxx) → To-Be MC(3xx/6xx) 변환은 SC_HS_DEF 등록값으로 검증됨.
        // ─────────────────────────────────────────────────────────────────
        #region 3층 BOX(3F BOX) 함수들
        private const string CV_PLC_3F_BOX = "04";   // 3F BOX CV PLC



        // ── ECS *4 대응 공개 함수 (기존 함수들과 동일 시그니처) ──
        /*
         * 신규 작업 접수(99 → 10 / 20)는 층이 아니라 작업 단위의 일이라
         * 본체를 공통(IOSchDB.JOB_ACCEPT)으로 올렸다. 세 스레드가 다 이 래퍼를
         * 갖고, 한 주기에는 잠금을 먼저 잡은 하나만 실제로 접수한다.
         * (전에는 1F 에만 있어 USE_1F=N 이면 3층·BOX 가 통째로 멈췄다)
         */
        public bool JobAccept(string strWH_TYP, string strPLC_NO, ref string pRTN_MSG)
        { return JOB_ACCEPT(strWH_TYP, "[JobAccept]", ref pRTN_MSG); }

        public bool StartInvokeCheck4(string strWH_TYP, string strPLC_NO, ref string pRTN_MSG)
        { return CV_STO_START_PLC(strWH_TYP, CV_PLC_3F_BOX, "[StartInvokeCheck4]", ref pRTN_MSG); }
        public bool RetInvokeCheck4(string strWH_TYP, string strPLC_NO, ref string pRTN_MSG)
        { return CV_RETHS_PLC(strWH_TYP, CV_PLC_3F_BOX, EN_RET_FLOOR.BOX, "[RetInvokeCheck4]", ref pRTN_MSG); }
        public bool ArrivedCheck4(string strWH_TYP, string strPLC_NO, ref string pRTN_MSG)
        { return CV_ARRIVE_PLC(strWH_TYP, CV_PLC_3F_BOX, "[ArrivedCheck4]", ref pRTN_MSG); }
        public bool DeleteDataStnCheck4(string strWH_TYP, string strPLC_NO, ref string pRTN_MSG)
        { return CV_DELETE_DATA_STN(strWH_TYP, CV_PLC_3F_BOX, "[DeleteDataStnCheck4]", ref pRTN_MSG); }
        public bool CheckBoxStoArrived(string strWH_TYP, string strPLC_NO, ref string pRTN_MSG)
        { return CHECK_PBOX_STO_REQUEST(strWH_TYP, CV_PLC_3F_BOX, "[CheckBoxStoArrived]", ref pRTN_MSG); }


        // ─────────────────────────────────────────────────────────────────
        // 공통 코어 1 : 3층 입고대 출발 (ECS StartInvokeCheck3/6 - NEW_JOB_ORDER 의 PLC 한정판)
        //   해당 PLC 입고대(START_POS)에 재하 + 구동대기('99') 작업 → CV 지시 + 상태 '15'
        // ─────────────────────────────────────────────────────────────────

        // ─────────────────────────────────────────────────────────────────
        // P-BOX 입고 요청 하기 
        //   대상 : 트랙번호 419, 420(ST 221, 222)
        // 
        // ─────────────────────────────────────────────────────────────────
        public bool CHECK_PBOX_STO_REQUEST(string strWH_TYP,
                                           string strPLC_NO,
                                           string strTitle,
                                       ref string pRTN_MSG)
        {
            try
            {
                int nSelCnt = 0;
                string strSql = "";
                string strMC_DECIDE = "419";    // 이거 밖에 없음!
                string strMC_DECIDE2 = "420";    // 이거 밖에 없음!
				
                string strFunction = pRTN_MSG = strTitle;

                strSql = "";
                strSql += CRLF + " SELECT  CD.MC_NO, CD.PLC_NO, IRM.LUGGNO1, IRM.LUGGNO2                ";
                strSql += CRLF + "   FROM  CV_DATA CD                                                   ";
                strSql += CRLF + "  INNER  JOIN IF_REQ_MST IRM                                          ";
                strSql += CRLF + "     ON  IRM.WH_TYP            = CD.WH_TYP                            ";
                strSql += CRLF + "    AND  IRM.MSG_TYP           = 'L'                                  ";
                strSql += CRLF + "    AND  IRM.IF_STATUS        <> 'N'                                  ";
                strSql += CRLF + "  WHERE  CD.WH_TYP             = :WH_TYP                              ";   // BOX 창고
                strSql += CRLF + "    AND  CD.MC_NO    IN ('"+ strMC_DECIDE + "','"+ strMC_DECIDE2 + "')";   // P-BOX H/S 입고대
                strSql += CRLF + "    AND  CD.SENSOR0_DATA_RD    = '1'                                  ";   // 재하
                strSql += CRLF + "    AND  CD.RET_READY_RD       = '1'                                  ";   // 출발 준비
                strSql += CRLF + "    AND  CD.AUTO_MODE_RD       = '1'                                  ";
                strSql += CRLF + "    AND  CD.OD_RQ_YN           = 'N'                                  ";
                strSql += CRLF + "    AND  CD.OD_RQ_FLAG         = 'N'                                  ";
                strSql += CRLF + "    AND  COALESCE(CD.TR_PAUSE_RD,'0') IN ('0','')                                  ";
                strSql += CRLF + "    AND  COALESCE(NULLIF(BTRIM(CD.ERROR_CODE, " + SQL_WS + "), ''), '0') IN ('0','00','000','0000')              ";
                _pBdb.mComMain.CommandType = CommandType.Text;
                _pBdb.mComMain.Parameters.Clear();
                _pBdb.mComMain.Parameters.Add("WH_TYP", DbLang.VARCHAR).Value = strWH_TYP;
                nSelCnt = _pBdb.ExcuteQry(strSql);
                if (nSelCnt < 0)
                {
                    pRTN_MSG += _pBdb.ErrMsg;
                    return false;
                }
                if (nSelCnt == 0)
                {
                    pRTN_MSG = "";
                    return true;
                }
                DataTable dtDecide = _pBdb.mDtMain.Copy();

                string strJOB_TYP = dtDecide.Rows[0]["JOB_TYP"].ToString() == "" ? "0" : dtDecide.Rows[0]["JOB_TYP"].ToString();
                string strLUGG_NO1 = "" + dtDecide.Rows[0]["LUGGNO1"].ToString() == "" ? "0" : dtDecide.Rows[0]["LUGGNO1"].ToString();
                string strLUGG_NO2 = "" + dtDecide.Rows[0]["LUGGNO2"].ToString() == "" ? "0" : dtDecide.Rows[0]["LUGGNO2"].ToString();
                string strCV_PLC = "" + dtDecide.Rows[0]["PLC_NO"].ToString() == "" ? "0" : dtDecide.Rows[0]["PLC_NO"].ToString();
                _pBdb.BeginTrans();

                //// 상위로 입고 요청을 하기 위한 테이블에 요청 
                if (UPDATE_IF_REQ_MST(strWH_TYP,
                                        "L",
                                        "1",
                                        "0", //strSTN_NO,
                                    ref pRTN_MSG,
                                        strLUGG_NO1,
                                        strLUGG_NO2) == false)
                {
                    _pBdb.Rollback();
                    return false;
                }

                pRTN_MSG = strFunction + "TRACK " + strMC_DECIDE + "번(P-Box 입고 HS)에서 HOST로 입고 요청 하였습니다.[LUGG_NO1:" + strLUGG_NO1 + "][LUGG_NO2:" + strLUGG_NO2 + "]";
                _pBdb.Commit();
                InsertLog(SCH_WH_TYP, pRTN_MSG, "", "", "0", ST_CV_RUN, strMC_DECIDE);

                return true;
            }
            catch (Exception ex)
            {
                pRTN_MSG = ex.ToString();
                _pBdb.Rollback();
                return false;
            }
        }


        // ─────────────────────────────────────────────────────────────────
        // 공통 코어 2 : 3층 출고HS → 픽킹 스테이션 지시 (ECS RetInvokeCheck3/6)
        //   S/C 반출 완료('29') + 출고 HS(SC_HS_DEF HS_NO='04') 재하 → CV 지시 + 상태 '15'
        //   ECS 와 동일하게 목적지 재매핑 없음 (JOB_MST.DEST_POS 그대로 지시 - 1층과 다름)
        // ─────────────────────────────────────────────────────────────────






        #endregion


        // ─────────────────────────────────────────────────────────────────
        // DB Helper
        // ─────────────────────────────────────────────────────────────────
        #region DB Helper






        // ─────────────────────────────────────────────────────────────────
        // BOX 라인 크레인 지시 - 레거시 ECS CSc::StoreRoutine / RetrieveRoutine (SC_1)
        //
        //   BOX 라인 크레인은 SC 11호기 하나다. (레거시 SC_1 = To-Be 911호기)
        //   PLT 크레인과 달리 층을 두 개 보지 않는다. 레거시 CLib::GetScHSTrackPerRank
        //   (Lib.cpp:534) 에서 SC_1 은 RANK_1 / RANK_2 두 자리만 쓴다.
        //
        //     RANK_1 = 입고 H/S  트랙 4020(포크1) / 4019(포크2)  -> To-Be 420 / 419
        //     RANK_2 = 출고 H/S  트랙 4010(포크1) / 4011(포크2)  -> To-Be 410 / 411
        //
        //   그래서 SC_DATA 에 실을 H/S 자리 번호는 1 과 2 이고, SC_HS_DEF.HS_NO 도 '02' 다.
        //   (3층 PLT 라인은 3 과 4, '04' 를 쓴다 - cThread_SCH_3F)
        //
        //   BOX 로 나갈 출고 작업은 도착 작업대로 가른다. 레거시 CLib::GetRank
        //   (Lib.cpp:2343) 가 RANK_2 를 돌려주는 3층 BOX 작업대가 STN_3F_BOX 다.
        //
        //   ※ 레거시 SC_1 은 Twin 포크다. 여기서는 1층/3층 PLT 판과 같이 포크1만 쓴다
        //     (USE_FK_OD='0'). 포크2 동시 지시(레거시 FetchScRetJobByScNumForTwinFork)는
        //     아직 넣지 않았다. 넣으려면 SC_DATA 의 _FK2_OD 자리를 같이 채우고
        //     USE_FK_OD 를 '1' 로 주면 된다.
        // ─────────────────────────────────────────────────────────────────
        #region BOX 라인 크레인 지시

        // SC_HS_DEF.HS_NO : BOX 출고 H/S (레거시 SC_1 의 RANK_2)
        private const string HS_NO_RET_BOX = "02";

        // SC_DATA 에 실을 H/S 자리 번호 = 레거시 RANK 값 그대로
        private const string HSPOS_STO_BOX = "1";   // RANK_1 (D176 입고 출발 H/S)
        private const string HSPOS_RET_BOX = "2";   // RANK_2 (D180 출고 도착 H/S)

        /*
         * 입고 H/S 트랙 둘. 트윈 포크라 같은 랭크에 H/S 가 둘이다.
         *   (기존 ECS : CLib::GetScHSTrackPerRank(SC_1, RANK_1, …))
         *     Single = 4020 -> 420  = 포크#1 쪽 (작업대 222)
         *     Twin   = 4019 -> 419  = 포크#2 쪽 (작업대 221)
         *   EcsDoc.cpp 가 SetRankCvTrack 에 Single 을, SetRankCvTrackForkTwo 에
         *   Twin 을 넣는다. 그래서 Single 이 포크#1 이다.
         */
        private const string STO_HS_BOX_FK1 = "420";
        private const string STO_HS_BOX_FK2 = "419";

        // 3층 BOX 출고 작업대 - 레거시 CLib::GetRank 가 RANK_2 를 돌려주는 자리
        private static readonly string[] STN_3F_BOX =
            { "211", "221", "222", "231", "241", "242", "251" };

        // ── ECS *4 대응 크레인 공개 함수 ──
        public bool StoHsCheck4(string strWH_TYP, string strPLC_NO, ref string pRTN_MSG)
        { return ScStoreRoutine(strWH_TYP, CV_PLC_3F_BOX, HSPOS_STO_BOX, HSPOS_RET_BOX, "[StoHsCheck4]", ref pRTN_MSG,
                                STO_HS_BOX_FK1, STO_HS_BOX_FK2); }
        public bool RetCmdCheck4(string strWH_TYP, string strPLC_NO, ref string pRTN_MSG)
        { return ScRetrieveRoutine(strWH_TYP, HS_NO_RET_BOX, "[RetCmdCheck4]", ref pRTN_MSG); }
        public bool ScCompleteCheck4(string strWH_TYP, string strPLC_NO, ref string pRTN_MSG)
        { return SC_COMP_CHK(strWH_TYP, "[ScCompleteCheck4]", ref pRTN_MSG, "!3"); }
        /*
         * P-BOX 창고 랙투랙 지시 (20 -> 21) (2026-11-30)
         *
         *   전에는 랙투랙 지시가 파렛트 창고(공통 스레드)에서만 돌아 P-BOX 랙투랙은 접수(20)된 채 나가지 않았다.
         *   기존 ECS 는 11호기도 다른 호기와 같이 CSc::InvokeCheck 가 출고 / 입고 다음에 랙투랙을 낸다.
         *   이 스레드(BOX)가 불러야 "입고 / 출고가 먼저" 확인이 P-BOX 용 RetHasWork / StoHasWork 를 탄다.
         *   공통 스레드의 랙투랙은 파렛트 창고만 보므로 겹치지 않는다. (bCommon = true : 공통 스레드가 살아 있어도 여기서 한다)
         *   포크#1 하나로만 간다.
         */
        public bool RackToRackCheck4(string strWH_TYP, string strPLC_NO, ref string pRTN_MSG)
        { return RACK_TO_RACK_ROUTINE(strWH_TYP, "[RackToRackCheck4]", ref pRTN_MSG, true); }

        // 구 ECS 차례 랭크 : P-BOX 크레인은 입고 1 / 출고 2 두 자리만 쓴다 (HSPOS_STO_BOX / HSPOS_RET_BOX 와 같은 값)
        private const int TURN_RANK_STO_BOX = 1;
        private const int TURN_RANK_RET_BOX = 2;

        /// <summary>BOX 로 나갈 출고 대기(20) 작업 목록. 인자 : WH_TYP  (ScRetrieveRoutine 과 차례 확인 RetHasWork 가 같이 쓴다)</summary>
        private string SqlBoxRetJobs()
        {
            string strSql = "";
            //   PAIR_LUGG_NO : 상위가 지시 전문에 실어 준 짝 작업번호. 트윈 짝을 찾는 데 쓴다.
            strSql += CRLF + " SELECT LUGG_NO, JOB_TYP, START_POS, START_LOCATION, DEST_POS ";
            strSql += CRLF + "      , COALESCE(NULLIF(BTRIM(PAIR_LUGG_NO), ''), '0') AS PAIR_LUGG_NO ";
            strSql += CRLF + "   FROM JOB_MST                                            ";
            strSql += CRLF + "  WHERE WH_TYP           = :WH_TYP                         ";
            strSql += CRLF + "    AND JOB_STATUS       = '" + ST_SC_WAIT + "'            ";   // 20 = SC 구동요구
            strSql += CRLF + "    AND DEST_POS IN (" + SqlInList(STN_3F_BOX) + ")       ";
            /*
             * @.짝을 잠깐 기다린다.
             *   상위는 출고 짝을 한 건씩 잇달아 내린다(첫 건은 짝 번호 0, 둘째 건이 첫 건을 가리킨다).
             *   첫 건을 받자마자 단독으로 내보내면 둘째 건이 1초 뒤에 와도 짝이 못 된다.
             *   그래서 짝 번호가 없고 들어온 지 5초가 안 됐으며 나를 짝으로 가리키는 작업도 없으면
             *   이번 주기는 후보에서 뺀다. (1055 단독 -> 1056 단독 -> 1056 완료가 1055 를 찾다 멈춘 일)
             */
            strSql += CRLF + "    AND (   COALESCE(NULLIF(BTRIM(PAIR_LUGG_NO), ''), '0') <> '0'                       ";
            strSql += CRLF + "         OR INS_DT <= " + DbLang.SYSDATE + " - INTERVAL '5 second'                          ";
            strSql += CRLF + "         OR EXISTS (SELECT 1 FROM JOB_MST J2 WHERE J2.WH_TYP = JOB_MST.WH_TYP               ";
            strSql += CRLF + "                       AND COALESCE(NULLIF(BTRIM(J2.PAIR_LUGG_NO), ''), '0') = JOB_MST.LUGG_NO ";
            strSql += CRLF + "                       AND J2.JOB_STATUS = '" + ST_SC_WAIT + "'))                           ";
            // @.우선순위가 먼저다(큰 값 먼저). 우선순위가 같은 것끼리는 접수 순(INS_DT)으로 고른다. 전에는 작업번호 순이었다. (2026-11-30, 공통 SqlRetJobs 와 같다)
            strSql += CRLF + "  ORDER BY " + SQL_JOB_PRIORITY("") + " DESC, INS_DT, LUGG_NO ";
            return strSql;
        }

        /// <summary>그 호기와 BOX 출고 H/S 가 출고 지시를 받을 수 있는 상태인가. 인자 : HS_NO, WH_TYP, SC_NO</summary>
        private string SqlBoxRetScHsReady()
        {
            string strSql = "";
            //   SC_TYP     : SINGLE / TWIN. 트윈이면 포크가 둘이다.
            //   PAIR_HS_NO : 포크#2 가 내려놓는 짝 H/S 트랙. 11호기는 410 의 짝이 411 이다.
            //                (기존 ECS : CLib::GetScHSTrackPerRank 가 RANK_2 에
            //                 Single 4010, Twin 4011 을 준다)
            strSql += CRLF + " SELECT SHD.HS_MC_NO, SD.SC_TYP                              ";
            strSql += CRLF + "      , COALESCE(NULLIF(BTRIM(SHD.PAIR_HS_NO), ''), '') AS PAIR_HS_NO ";
            strSql += CRLF + "   FROM SC_DATA SD                                        ";
            strSql += CRLF + "  INNER JOIN SC_HS_DEF SHD                                ";
            strSql += CRLF + "     ON SHD.WH_TYP          = SD.WH_TYP                   ";
            strSql += CRLF + "    AND SHD.SC_NO           = SD.SC_NO                    ";
            strSql += CRLF + "    AND SHD.HS_NO           = :HS_NO                      ";   // BOX 출고 H/S
            strSql += CRLF + "    AND SHD.HS_USE_YN       = 'Y'                         ";
            strSql += CRLF + "  INNER JOIN CV_DATA CD                                   ";
            strSql += CRLF + "     ON CD.WH_TYP           = SD.WH_TYP                   ";
            strSql += CRLF + "    AND CD.MC_NO            = SHD.HS_MC_NO                ";
            strSql += CRLF + "  WHERE SD.WH_TYP           = :WH_TYP                     ";
            strSql += CRLF + "    AND SD.SC_NO            = :SC_NO                      ";
            strSql += SQL_SC_READY;                 // 크레인이 지시를 받을 수 있는 상태인가
            strSql += SQL_SC_RET_NOT_SUSPEND;       // 출고 정지가 아닌가
            strSql += CRLF + "    AND CD.SENSOR0_DATA_RD  = '0'                         ";   // 출고 H/S 가 비어 있다
            strSql += CRLF + "    AND COALESCE(NULLIF(BTRIM(CD.LUGG_NO_RD, " + SQL_WS + "), ''), '0')       IN ('0','0000')            ";
            strSql += CRLF + "    AND CD.AUTO_MODE_RD     = '1'                         ";
            strSql += CRLF + "    AND COALESCE(NULLIF(BTRIM(CD.ERROR_CODE, " + SQL_WS + "), ''), '0') IN ('0','00','000','0000')               ";
            strSql += SQL_HS_NOT_PAUSED;            // 출고 H/S 가 멈춰 있지 않은가
            return strSql;
        }

        /*
         * 차례 확인용 : 이 호기에 지금 지시할 수 있는 BOX 출고가 있는가. (2026-11-30)
         *
         *   공통 RetHasWork 는 팔레트 작업대(103~105 / 200~215)로 나갈 작업만 찾는다. P-BOX 출고는 도착지가 211~251 이라
         *   늘 "없음" 이 나와, 입고 쪽이 출고에 양보하는 일이 없었다. 여기서는 ScRetrieveRoutine 이 쓰는 조회 그대로 본다.
         *   P-BOX 크레인의 출고 랭크는 2 하나다. 다른 랭크는 일감이 없다.
         */
        protected override bool RetHasWork(string strWH_TYP, string strScNo, int nRank)
        {
            if (nRank != TURN_RANK_RET_BOX) return false;

            _pBdb.mComMain.CommandType = CommandType.Text;
            _pBdb.mComMain.Parameters.Clear();
            _pBdb.mComMain.Parameters.Add("HS_NO",  DbLang.VARCHAR).Value = HS_NO_RET_BOX;
            _pBdb.mComMain.Parameters.Add("WH_TYP", DbLang.VARCHAR).Value = strWH_TYP;
            _pBdb.mComMain.Parameters.Add("SC_NO",  DbLang.VARCHAR).Value = strScNo;
            if (_pBdb.ExcuteQry(SqlBoxRetScHsReady()) <= 0)
                return false;

            _pBdb.mComMain.CommandType = CommandType.Text;
            _pBdb.mComMain.Parameters.Clear();
            _pBdb.mComMain.Parameters.Add("WH_TYP", DbLang.VARCHAR).Value = strWH_TYP;
            if (_pBdb.ExcuteQry(SqlBoxRetJobs()) <= 0)
                return false;
            DataTable dtJob = _pBdb.mDtMain.Copy();

            for (int i = 0; i < dtJob.Rows.Count; i++)
            {
                if (IsRetJobType(dtJob.Rows[i]["JOB_TYP"].ToString()) == false)
                    continue;
                string strSc = dtJob.Rows[i]["START_POS"].ToString();
                if (IsScNo(strSc) == false)
                {
                    if (GetScNoByLocation(dtJob.Rows[i]["START_LOCATION"].ToString(), ref strSc, strWH_TYP) == false)
                        continue;
                }
                if (strSc.Trim() == strScNo.Trim())
                    return true;
            }
            return false;
        }

        /*
         * 차례 확인용 : 이 호기에 지금 지시할 수 있는 BOX 입고가 있는가. (2026-11-30)
         *
         *   공통 StoHasWork 는 팔레트 입고 H/S(CV PLC 02 / 05, 03 / 06)만 본다. P-BOX 입고 H/S 는 PLC 04 에 있다.
         *   포크#1 쪽 H/S(420)에 화물이 있어야 지시가 나간다. 포크#2 쪽(419)에만 있으면 ScStoreRoutine 이 지시하지 않으므로
         *   그때는 "없음" 으로 답한다. (있다고 하면 출고가 나가지 않을 입고에 양보하게 된다)
         */
        protected override bool StoHasWork(string strWH_TYP, string strScNo, int nRank)
        {
            if (nRank != TURN_RANK_STO_BOX) return false;

            string strSql = SqlStoCandidates(CRLF + "    AND CD.PLC_NO           = :CV_PLC                     ",
                                             CRLF + "    AND SD.SC_NO            = :SC_NO                      ");
            _pBdb.mComMain.CommandType = CommandType.Text;
            _pBdb.mComMain.Parameters.Clear();
            _pBdb.mComMain.Parameters.Add("WH_TYP", DbLang.VARCHAR).Value = strWH_TYP;
            _pBdb.mComMain.Parameters.Add("CV_PLC", DbLang.VARCHAR).Value = CV_PLC_3F_BOX;
            _pBdb.mComMain.Parameters.Add("SC_NO",  DbLang.VARCHAR).Value = strScNo;
            int nCnt = _pBdb.ExcuteQry(strSql);
            for (int i = 0; i < nCnt; i++)
            {
                if (_pBdb.mDtMain.Rows[i]["MC_NO"].ToString().Trim() == STO_HS_BOX_FK1)
                    return true;
            }
            return false;
        }

        // ─────────────────────────────────────────────────────────────────
        // BOX 출고 지시 (20 -> 21) - 레거시 CSc::RetrieveRoutine(RANK_2) + Retrieve
        //   상위가 넣은 출고 작업 중 BOX 로 나갈 것만 골라 크레인에 넘긴다.
        //     꺼낼 곳     : JM.START_LOCATION (랙 위치)
        //     내려놓을 곳 : 그 호기의 BOX 출고 H/S (SC_HS_DEF.HS_NO='04')
        //     크레인      : JM.START_POS (출고 작업은 출발지가 호기다)
        //   출고 H/S 가 비어 있어야 크레인이 내려놓을 수 있다.
        //   이어받는 곳은 CV_RETHS_PLC 다. 그쪽이 JM.HS_TRACK_NO 로 트랙을 찾으므로
        //   여기서 그 값을 채워 준다.
        // ─────────────────────────────────────────────────────────────────
        private bool ScRetrieveRoutine(string strWH_TYP, string strHS_NO, string strTitle, ref string pRTN_MSG)
        {
            try
            {
                int nSelCnt = 0;
                string strSql = "";

                pRTN_MSG = strTitle;

                // ── 1) BOX 로 나갈 출고 작업만 고른다 (호기는 아직 모른다)
                //      레거시 CLib::GetRank 가 RANK_2 를 주는 BOX 작업대
                strSql = SqlBoxRetJobs();

                _pBdb.mComMain.CommandType = CommandType.Text;
                _pBdb.mComMain.Parameters.Clear();
                _pBdb.mComMain.Parameters.Add("WH_TYP", DbLang.VARCHAR).Value = strWH_TYP;

                nSelCnt = _pBdb.ExcuteQry(strSql);
                if (nSelCnt < 0)
                {
                    pRTN_MSG += _pBdb.ErrMsg;
                    return false;
                }
                if (nSelCnt == 0)
                {
                    pRTN_MSG = "";
                    return true;
                }

                DataTable dtJob = _pBdb.mDtMain.Copy();

                string strLUGG_NO = "", strJOB_TYP = "", strSC_NO = "", strSTART_LOC = "";
                string strDEST_POS = "", strHS_MC_NO = "";
                string strSC_TYP = "", strPAIR_HS = "";
                int    nJobRow = -1;
                bool bFound = false;
                HashSet<string> setSkip = new HashSet<string>();   // 이번 주기에 건너뛸 호기

                for (int i = 0; i < dtJob.Rows.Count; i++)
                {
                    strLUGG_NO   = dtJob.Rows[i]["LUGG_NO"].ToString();
                    strJOB_TYP   = dtJob.Rows[i]["JOB_TYP"].ToString();
                    strSTART_LOC = dtJob.Rows[i]["START_LOCATION"].ToString();
                    strDEST_POS  = dtJob.Rows[i]["DEST_POS"].ToString();

                    if (IsRetJobType(strJOB_TYP) == false)
                        continue;

                    // ── 3) 호기를 정한다. 상위가 호기를 줬으면 그대로, 아니면 랙 뱅크에서 구한다.
                    strSC_NO = dtJob.Rows[i]["START_POS"].ToString();
                    if (IsScNo(strSC_NO) == false)
                    {
                        // @.P-BOX 는 뱅크만 보면 901 이 나온다. 창고를 함께 넘긴다.
                        if (GetScNoByLocation(strSTART_LOC, ref strSC_NO, strWH_TYP) == false)
                            continue;
                    }

                    if (setSkip.Contains(strSC_NO))
                        continue;   // 이번 주기에 이미 확인했다 (받을 수 없거나 입고 차례)

                    // ── 4) 그 호기와 BOX 출고 H/S 가 지시를 받을 수 있는 상태인지 본다
                    strSql = SqlBoxRetScHsReady();

                    _pBdb.mComMain.CommandType = CommandType.Text;
                    _pBdb.mComMain.Parameters.Clear();
                    _pBdb.mComMain.Parameters.Add("HS_NO",  DbLang.VARCHAR).Value = strHS_NO;
                    _pBdb.mComMain.Parameters.Add("WH_TYP", DbLang.VARCHAR).Value = strWH_TYP;
                    _pBdb.mComMain.Parameters.Add("SC_NO",  DbLang.VARCHAR).Value = strSC_NO;

                    nSelCnt = _pBdb.ExcuteQry(strSql);
                    if (nSelCnt < 0)
                    {
                        pRTN_MSG += _pBdb.ErrMsg;
                        return false;
                    }
                    if (nSelCnt == 0)
                    {
                        setSkip.Add(strSC_NO);
                        continue;   // 아직 받을 수 없다
                    }

                    strHS_MC_NO = _pBdb.mDtMain.Rows[0]["HS_MC_NO"].ToString();
                    strSC_TYP   = _pBdb.mDtMain.Rows[0]["SC_TYP"].ToString().Trim().ToUpper();
                    strPAIR_HS  = _pBdb.mDtMain.Rows[0]["PAIR_HS_NO"].ToString().Trim();

                    // @.구 ECS(CSc::InvokeCheck)처럼 입고 / 출고 차례를 지킨다. 입고 차례이고 입고 H/S 에 지시할 화물이 있으면 이번 주기는 양보한다. (2026-11-30)
                    //   전에는 이 루틴이 차례를 보지 않았다. 지시 스레드가 입고 점검 다음에 출고 점검을 돌기 때문에, 입고 화물이 이어서 올라오면
                    //   크레인이 빌 때마다 입고가 먼저 잡아 출고가 계속 밀렸다.
                    if (!TurnAllowedDb(strWH_TYP, strSC_NO, false, TURN_RANK_RET_BOX))
                    {
                        setSkip.Add(strSC_NO);
                        continue;
                    }

                    nJobRow     = i;
                    bFound = true;
                    break;
                }

                if (bFound == false)
                {
                    pRTN_MSG = "";
                    return true;
                }

                /*
                 * 5) 트윈이면 짝을 하나 더 찾는다.
                 *
                 *   P-BOX 크레인은 포크가 둘이다. 짝을 지어 보내면 한 번 들어가서
                 *   두 개를 집어 온다. 짝이 없으면 예전처럼 하나만 간다.
                 *
                 *   기존 ECS 와 같은 조건으로 고른다.
                 *     (EcsSv/Job.cpp CJob::FetchScRetJobByScNumForTwinFork)
                 *     ㄱ. 짝 작업번호(PAIR_LUGG_NO)로 먼저 찾는다.
                 *     ㄴ. 없으면 같은 호기의 다른 출고를 훑는다.
                 *     ㄷ. 지시 대기(20)인 출고여야 한다. 위 후보 목록이 그것만 담고 있다.
                 *     ㄹ. 자리가 포크#1 과 같으면 안 된다. 같은 칸이다.
                 *     ㅁ. 베이가 작은 쪽이 포크#1 로 간다. 같은 뱅크·단일 때만 맞바꾼다.
                 *     ㅂ. 포크#2 가 될 쪽의 베이는 100 보다 작아야 한다.
                 *         (EcsDef.h BAY_CNT_W_BOX = 100, EcsSv/Sc.cpp 756~781)
                 *
                 *   그리고 포크#2 가 내려놓을 짝 H/S(411)도 비어 있어야 한다.
                 *   (기존 ECS : GetRankCvTrackInfoForkTwo + IsRetHomeStandReady)
                 *
                 *   ※ 기존 ECS 의 Melsec-Q 쪽 CSc::Retrieve 는 포크#2 자리를 아예
                 *     보내지 않는다(D171 부터 22워드만, D181=0). 그래서 현장도 한
                 *     개씩 일해 왔다. 포크#2 워드(D182~D190)는 우리 SC 태스크가
                 *     이미 쓰고 있으므로 여기서 채워 주면 둘이 함께 나간다.
                 */
                string strLUGG_NO_FK2 = "0";
                string strSTART_LOC_FK2 = "";

                // @.현장 SC_DATA.SC_TYP 는 "DOUBLE" 로 들어 있다. "TWIN" 만 보면 영영 안 걸린다.
                bool bTwinSc = (strSC_TYP == "TWIN") || (strSC_TYP == "DOUBLE");

                if (bTwinSc && (strPAIR_HS != "") && (nJobRow >= 0))
                {
                    if (IsRetHsTrackReady(strWH_TYP, strPAIR_HS))
                    {
                        string strPairOfFk1 = dtJob.Rows[nJobRow]["PAIR_LUGG_NO"].ToString().Trim();

                        for (int nPass = 0; (nPass < 2) && (strLUGG_NO_FK2 == "0"); nPass++)
                        {
                            for (int k = 0; k < dtJob.Rows.Count; k++)
                            {
                                if (k == nJobRow) continue;

                                string strLugg2 = dtJob.Rows[k]["LUGG_NO"].ToString();
                                string strTyp2  = dtJob.Rows[k]["JOB_TYP"].ToString();
                                string strLoc2  = dtJob.Rows[k]["START_LOCATION"].ToString();
                                string strPair2 = dtJob.Rows[k]["PAIR_LUGG_NO"].ToString().Trim();

                                if (IsRetJobType(strTyp2) == false) continue;

                                // 같은 호기여야 한다
                                string strSc2 = dtJob.Rows[k]["START_POS"].ToString();
                                if (IsScNo(strSc2) == false)
                                {
                                    if (GetScNoByLocation(strLoc2, ref strSc2, strWH_TYP) == false) continue;
                                }
                                if (strSc2 != strSC_NO) continue;

                                // 같은 칸이면 짝이 아니다
                                if (strLoc2 == strSTART_LOC) continue;

                                // 첫 바퀴는 짝 번호가 맞는 것만, 둘째 바퀴는 아무거나
                                if (nPass == 0)
                                {
                                    bool bPaired = ((strPairOfFk1 != "0") && (strPairOfFk1 == strLugg2))
                                                || ((strPair2     != "0") && (strPair2     == strLUGG_NO));
                                    if (bPaired == false) continue;
                                }

                                strLUGG_NO_FK2   = strLugg2;
                                strSTART_LOC_FK2 = strLoc2;
                                break;
                            }
                        }

                        // 베이 순서를 맞춘다. 묶을 수 없으면 하나만 간다.
                        if (strLUGG_NO_FK2 != "0")
                        {
                            if (ArrangeTwinByBay(ref strLUGG_NO, ref strSTART_LOC,
                                                 ref strLUGG_NO_FK2, ref strSTART_LOC_FK2) == false)
                            {
                                strLUGG_NO_FK2   = "0";
                                strSTART_LOC_FK2 = "";
                            }
                        }
                    }
                }

                _pBdb.BeginTrans();

                if (UpdateScData(strSC_NO, JT_RET, strLUGG_NO, strSTART_LOC, "",
                                 HSPOS_STO_BOX, HSPOS_RET_BOX, ref pRTN_MSG,
                                 strLUGG_NO_FK2, strSTART_LOC_FK2, "") == false)
                {
                    _pBdb.Rollback();
                    pRTN_MSG = "";
                    return true;    // 크레인 미준비 - 다음 사이클 재시도
                }

                // 이어받을 CV_RETHS_PLC 가 HS_TRACK_NO 로 BOX 출고 H/S 트랙을 찾는다
                if (UPDATE_JOB_DATA(ST_SC_RUN, strLUGG_NO, strWH_TYP, strJOB_TYP, ref pRTN_MSG,
                                    "0", "0", strHS_MC_NO, "0", "0", strLUGG_NO_FK2) == false)
                {
                    _pBdb.Rollback();
                    return false;
                }

                // @.단독으로 나가면 상위가 적어 준 짝 번호를 지운다. 남겨 두면 완료 처리가 그 짝(이미
                //   따로 끝난 작업)을 같이 닫으려다 실패해 이 작업이 구동중(21)에 영원히 멈춘다.
                if (strLUGG_NO_FK2 == "0")
                {
                    string strSqlPair = CRLF + " UPDATE JOB_MST SET PAIR_LUGG_NO = '0' WHERE WH_TYP = :WH_TYP AND LUGG_NO = :LUGG_NO ";
                    _pBdb.mComMain.CommandType = CommandType.Text;
                    _pBdb.mComMain.Parameters.Clear();
                    _pBdb.mComMain.Parameters.Add("WH_TYP",  DbLang.VARCHAR).Value = strWH_TYP;
                    _pBdb.mComMain.Parameters.Add("LUGG_NO", DbLang.VARCHAR).Value = strLUGG_NO;
                    if (_pBdb.ExcuteNonQry(strSqlPair) < 0) { _pBdb.Rollback(); pRTN_MSG += _pBdb.ErrMsg; return false; }
                }

                /*
                 * 포크#2 작업도 같이 구동중으로 돌린다.
                 *
                 *   한 번의 크레인 동작으로 둘이 함께 나가므로, 한쪽만 돌려 두면
                 *   다음 주기에 그 작업이 다시 후보로 올라와 또 지시된다.
                 *
                 *   H/S 트랙은 서로 다르다. 포크#1 은 410, 포크#2 는 짝 H/S(411) 에
                 *   내려놓는다. 이어받는 CV_RETHS_PLC 가 HS_TRACK_NO 로 트랙을
                 *   찾으므로 각자의 트랙을 넣어야 제 화물을 집어 간다.
                 *
                 *   짝 작업번호도 서로를 가리키게 넣어 둔다. 완료 쪽에서 둘을
                 *   함께 보려면 그 고리가 필요하다.
                 */
                if (strLUGG_NO_FK2 != "0")
                {
                    if (UPDATE_JOB_DATA(ST_SC_RUN, strLUGG_NO_FK2, strWH_TYP, strJOB_TYP, ref pRTN_MSG,
                                        "0", "0", strPAIR_HS, "0", "0", strLUGG_NO) == false)
                    {
                        _pBdb.Rollback();
                        return false;
                    }
                }

                if (strLUGG_NO_FK2 == "0")
                {
                    pRTN_MSG = strTitle + strSC_NO + "호기에 BOX 출고를 지시하였습니다. [작업번호:" + strLUGG_NO
                             + "][출발LOC:" + strSTART_LOC + "][출고H/S:" + strHS_MC_NO + "][도착지:" + strDEST_POS + "]";
                }
                else
                {
                    pRTN_MSG = strTitle + strSC_NO + "호기에 BOX 출고를 트윈(포크#1,#2)으로 지시하였습니다."
                             + " [포크#1 작업번호:" + strLUGG_NO     + "][출발LOC:" + strSTART_LOC     + "][출고H/S:" + strHS_MC_NO + "]"
                             + " [포크#2 작업번호:" + strLUGG_NO_FK2 + "][출발LOC:" + strSTART_LOC_FK2 + "][출고H/S:" + strPAIR_HS  + "]"
                             + " [도착지:" + strDEST_POS + "]";
                }
                _pBdb.Commit();
                TurnDone(strSC_NO, false, TURN_RANK_RET_BOX);   // 방금 출고를 냈다 - 다음은 입고 차례
                InsertLog(SCH_WH_TYP, pRTN_MSG, "", "", strLUGG_NO, ST_SC_RUN, strHS_MC_NO, strSC_NO);
                return true;
            }
            catch (Exception ex)
            {
                pRTN_MSG = strTitle + ex.ToString();
                _pBdb.Rollback();
                return false;
            }
        }
        #endregion
        #endregion
    }
}
