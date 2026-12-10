using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using Samoh_Lib;
using System.Data;
using System.Data.OleDb;
using log4net;
using log4net.Config;
using System.Windows.Forms;
using System.Runtime.CompilerServices;
using NpgsqlTypes;

namespace WCS_TASK_SC
{
	//2014 조형준 메모리에 Cv 상태를 저장한다.
	public class SCData
	{
		private string HexaScValue;
		public string HEXA_SC_VALUE
		{
			get { return HexaScValue; }
			set { HexaScValue = value; }
		}

        private int ScErrCd;
        public int ERR_CODE_RD
        {
            get { return ScErrCd; }
            set { ScErrCd = value; }
        }

        private string OpMode;
        public string OP_MODE
        {
            get { return OpMode; }
            set { OpMode = value; }
        }

        private string OnlineModeRd;
        public string ONLINE_MODE_RD 
        {
            get { return OnlineModeRd; }
            set { OnlineModeRd = value; }
        }

        private string AutoModeRd;
        public string AUTO_MODE_RD
        {
            get { return AutoModeRd; }
            set { AutoModeRd = value; }
        }

        private string UcstatusRd;
        public string UCSTATUS_RD
        {
            get { return UcstatusRd; }
            set { UcstatusRd = value; }
        }

        private string ActiveModeRd;
        public string ACTIVE_MODE_RD
        {
            get { return ActiveModeRd; }
            set { ActiveModeRd = value; }
        }

		public SCData()
		{
			HEXA_SC_VALUE = "";
            OP_MODE = "";
            ONLINE_MODE_RD = "";
            AUTO_MODE_RD = "";
            UCSTATUS_RD = "";
            ACTIVE_MODE_RD = "";
		}
	}

    public class ScThread : maindefine
    {

        public PsMsgView callPsMsgView = null;
        public PfSetStatImgViewDB callPicDb = null;
        public PfSetStatImgViewSOCKET callPicSocket = null;

        public int m_nThNo = 0;

        // @.통신 한 바퀴 뒤 쉬는 시간(ms)과 응답 확인 간격(ms). 기본은 예전 그대로 30 / 30. (2026-11-22)
        //   WCS_DB.INI [COMM<n>] LOOP_SLEEP_MS, RECV_POLL_MS 로 크레인(SC)마다 바꿀 수 있다. (RECV_POLL_MS=0 : 쉬지 않고 확인)
        private int m_nLoopSleepMs = 30;
        private int m_nRecvPollMs = 30;
        public string m_strWh_typ = "";

        /*
         * GfSideOfBank :: 크레인에 보낼 뱅크 번호.
         *
         *   크레인은 제 양옆 두 랙만 가리면 되므로 전역 뱅크 번호를 그대로
         *   받지 않는다. 왼쪽이면 1, 오른쪽이면 2 다.
         *
         *   기존 ECS 도 같다. (EcsSv/Sc.cpp CSc::GetSide)
         *     return ((atoi(strLocation.Mid(0, 2)) + 1) % 2) + 1;
         *   홀수 뱅크 -> 1, 짝수 뱅크 -> 2. 모든 호기가 이렇게 받는다.
         *     1호기 뱅크 1,2   -> 1,2
         *     2호기 뱅크 3,4   -> 1,2
         *     …
         *     11호기 뱅크 21,22 -> 1,2   (P-BOX)
         *
         *   DB(SC_DATA, JOB_MST)에는 참 뱅크 번호를 그대로 둔다. 접는 것은
         *   PLC 로 내보내는 이 순간뿐이다. 기존 ECS 도 CSc::Store 에서만 접는다.
         *
         *   0 은 랙 자리가 아니라는 뜻이라(H/S 쪽) 그대로 0 으로 둔다.
         */
        private int GfSideOfBank(int nBank)
        {
            if (nBank <= 0) return 0;

            return ((nBank + 1) % 2) + 1;
        }
        public string m_strEqmtTyp = "";
        public string m_strPlc_No = "";
        public string m_strScNo = "";
        // @.PLC 에는 썼는데 DB 의 "보냄" 표시(OD_RQ_YN = 'N')를 못 한 지시. 같은 지시를 PLC 에 다시 쓰지 않으려고 기억한다. (2026-11-23)
        private string m_strOdSentKey = "";

        /*
         * @.지시 수령 확인 (2026-12-08) - 기존 ECS CSc::StoreRoutine / RetrieveRoutine 의 "작업지시가 되지 않았으면" 확인을 옮긴 것
         *
         *   전에는 D171 ~ 쓰기가 소켓으로 나가기만 하면 "지시 성공" 으로 보고 내부 작업번호(ITN_LUGG_FK1/2)를 적었다.
         *   크레인이 받은 값을 검사하다 거부하면(예: 0203 작업대 용도 이상) 크레인은 앞 작업번호를 그대로 들고 서 있는데
         *   내부 작업번호만 새 번호가 되어, 작업은 SC 구동중(21)에 멈추고 그 호기에는 다음 지시도 나가지 않았다.
         *   (2026-12-08 현장 904호기 : 크레인 작업번호 1190 / 내부 작업번호 4530 / 에러 0203)
         *
         *   크레인은 지시를 받아들이면 D171 ~ 을 D111 ~ 로 옮긴다. 그래서 쓴 뒤 D112(포크#1) / D122(포크#2) 작업번호가
         *   지시한 번호가 되는지 본다. 기존 ECS 는 2초 뒤 한 번 읽었고, 여기서는 그 시간 동안 짧게 되풀이해 읽어
         *   받아들인 것이 보이면 바로 끝낸다. (정상 지시가 2초씩 늦어지지 않게)
         *     받았다      : OD_RQ_YN = 'N', 내부 작업번호 기록, OD_RQ_FLAG = 'A'
         *                   IO_SCH 가 'A' 를 보고 작업을 SC 구동중(21)으로 올린다. (지시만으로는 21 로 올리지 않는다. 2026-12-10)
         *     아직 안 받았다 : OD_RQ_YN = 'N', OD_RQ_FLAG = 'F' (수령 대기). 작업 상태는 지시 전 그대로다.
         *                   크레인은 거부한 지시를 들고 있다가 에러를 풀면 실행한다. (2026-12-10 904호기 작업 1817 : 6분 뒤 실행)
         *                   그래서 5초에서 끊지 않고 ScPendingOrderCheck 가 계속 지켜본다. 끝나는 경우는
         *                     가) D112 / D122 가 지시한 번호가 됐다          -> 내부 작업번호 기록, 'A'
         *                     나) 에러 없이 액티브 대기가 OD_RELEASE_MS 이어졌다 -> 크레인이 들고 있지 않다. 'N' (IO 가 다시 지시)
         *                     다) 작업자가 삭제(DELFK)했다                  -> 'N'
         *     받지 않은 것이 잇달아 OD_FAIL_ESTOP_CNT 번이면 비상정지(EMERGENCY)를 낸다. (기존 ECS 의 5번째 비상정지)
         *
         *   WCS_DB.INI [SC_OD] (호기별로 다르게 하려면 [COMM<n>] 에 같은 키)
         *     OD_CONFIRM         = 1      수령 확인을 한다. 0 이면 전과 같다 (쓰기 성공 = 지시 성공)
         *     OD_CONFIRM_MS      = 2000   받기를 기다리는 시간
         *     OD_RECHECK_MS      = 3000   그래도 받지 않았을 때, 실패로 정하기 전에 더 기다렸다 다시 확인하는 시간
         *                                 (곧바로 다시 지시하면 위험하다. 기존 ECS 의 "실패가 가짜 실패인지 확인한다" 3초)
         *                                 쓰기 자체가 실패했을 때도 이 시간 뒤 크레인 작업번호를 읽어, 지시한 번호면 받은 것으로 처리한다.
         *     OD_FAIL_ESTOP      = 1      잇달아 실패하면 비상정지를 낸다 (기존 ECS [AUTO_SC_EMERENCY] EStop)
         *     OD_FAIL_ESTOP_CNT  = 5      몇 번째에 내는가
         *     OD_RELEASE_MS      = 5000   수령 대기 중에 에러 없는 액티브 대기가 이만큼 이어지면 대기를 푼다 (2026-12-10)
         */
        private int m_nOdReleaseMs = 5000;
        private int m_nPendChkTick = 0;         // 수령 대기를 마지막으로 확인한 시각
        private int m_nPendIdleTick = 0;        // 수령 대기 중에 크레인이 정상 대기로 보이기 시작한 시각. 0 = 아니다
        private bool m_bRdIdle = false;         // 방금 읽은 크레인이 온라인 / 자동 / 액티브 / 대기 / 에러 없음 인가
        private byte[] m_byRdRaw = new byte[72];    // 방금 읽은 D95 ~ D130 원본 (0203 기록용)
        private int m_nDiagPrevErr = 0;         // 0203 이 새로 뜬 순간을 가리려고 앞의 에러코드를 둔다
        private string m_strDiagOrder = null;   // 마지막으로 0203 기록을 남긴 지시
        private int m_nDiagTick = 0;            // 그 시각
        private string m_strPrevOrder = "";     // 바로 앞 지시 (0203 기록용)
        private string m_strCurOrder = "";      // 지금 지시
        private string m_strCurOrderLugg = "";
        private bool m_bOdConfirm = true;
        private int m_nOdConfirmMs = 2000;
        private int m_nOdRecheckMs = 3000;
        private bool m_bOdFailEstop = true;
        private int m_nOdFailEstopCnt = 5;
        private int m_nOdSentResult = 0;        // m_strOdSentKey 의 지시를 크레인이 받았는가. 0 = 아직 모름 / 1 = 받았다 / 2 = 받지 않았다
        private string m_strOdTriedKey = "";    // 쓰기가 실패한 지시. 다시 쓰기 전에 크레인이 이미 받았는지 본다 (기존 ECS 의 "가짜 실패" 확인)
        private int m_nOdFailCount = 0;         // 잇달아 받지 않은 횟수. 한 번 받으면 0
        // 방금 읽은 크레인 값. ScReadStatus 가 읽을 때마다 넣는다.
        private int m_nRdLuggFk1 = 0;           // D112 포크#1 작업번호
        private int m_nRdLuggFk2 = 0;           // D122 포크#2 작업번호
        private int m_nRdErrCode = 0;           // D105 에러코드
        public string m_strMcNo = "";
        public string m_strScGrpNo = "";
        public string m_strIp = "";
        public string m_strCurPort = "";
        public string m_strFromPort = "";
        public string m_strToPort = "";
        public int m_nPortCnt = 0;
        public string m_strConnectString = "";
        public string m_strLogFileNm = "";
        public int m_nCnt = 0;
        public int m_nCurPort = 0;
        public int m_nFromPort = 0;
        public int m_nToPort = 0;
        int nSelCnt = 0;
        public string m_strLogMsg = "";
        public bool m_blHostErrSendYN = false;
        public bool m_blHostSendYN = false;
        public bool m_blConnectYn = false;
       

        public string m_firstErr = "";
        public int m_firstErrChk = 0;
        public int m_nRetCd = 0;
        private string _strErrorMsg = "";
        public string m_strRtnMsg;
        private MelsecQ3EProtocol m_msQPlc;
        public Thread m_thThread;
        public SYS_MAIN m_frmMain;

        /*
         * 수동 통신 절단 지시. (CV 통합판과 동일한 방식)
         *
         *   화면의 소켓 상태 아이콘을 눌러 "통신연결 해제" 를 고르면 참이 된다.
         *   - 스레드 본체(Thread_Doing)는 이 플래그를 보고 소켓을 닫고 내려간다.
         *   - 메인폼의 Thread_Tick 은 이 플래그가 선 슬롯을 재기동하지 않는다.
         *   UI 스레드가 쓰고 통신 스레드가 읽으므로 volatile 로 가시성을 보장한다.
         */
        public volatile bool m_bManualStop = false;

        private bool m_bOpen;
        public bool IsOpen { get { return m_bOpen; } set { m_bOpen = value; } } //프로그램 화면표시용.

        public PictureBox m_picStatOp = null;
        public PictureBox m_picStatDbCn = null;

		//Dictionary 객체를 생성함.
		//2014 조형준.
		Dictionary<int, SCData> ScDic = new Dictionary<int, SCData>();

		string strSql = "";
		string CRLF = "\r\n";
		int ReqCnt = 0;

        public ScThread(int nThNo,
						string strWh_Typ,
                        string strEqmtTyp,
                        string strPlc_No,
                        string strSc_No,
                        string strMc_No,
                        string strSc_Grp_No,
                        string strIp,
                        string strCurPort,
                        string strFromPort,
                        string strToPort,
                           int nPortCnt,
                        string strConnectString,
                        string strLogFileNm)
        {
            m_nThNo = nThNo;
            m_strWh_typ = strWh_Typ;
            m_strEqmtTyp = strEqmtTyp;
            m_strPlc_No = strPlc_No;
            m_strScNo = strSc_No;
            m_strMcNo = strMc_No;
            m_strScGrpNo = strSc_Grp_No;
            m_strIp = strIp;
            m_strCurPort = strCurPort;
            m_strFromPort = strFromPort;
            m_strToPort = strToPort;

            m_nCurPort = Convert.ToInt32(0 + m_strCurPort);
            m_nFromPort = Convert.ToInt32(0 + m_strFromPort);
            m_nToPort = Convert.ToInt32(0 + m_strToPort);

            m_strConnectString = strConnectString;
            m_strLogFileNm = strLogFileNm;
            m_nPortCnt = nPortCnt;

            IsOpen = false;
            m_msQPlc = new MelsecQ3EProtocol(m_strConnectString);
            m_msQPlc.IsHex = true;

            m_nLoopSleepMs = cDefApi.GsGetCommInt(m_nThNo, "LOOP_SLEEP_MS", 30);
            m_nRecvPollMs = cDefApi.GsGetCommInt(m_nThNo, "RECV_POLL_MS", 30);
            if (m_nLoopSleepMs < 0) m_nLoopSleepMs = 0;
            m_msQPlc.RecvPollMs = m_nRecvPollMs;

            // @.지시 수령 확인 설정 (2026-12-08)
            m_bOdConfirm = (cDefApi.GsGetScOdInt(m_nThNo, "OD_CONFIRM", 1) != 0);
            m_nOdConfirmMs = cDefApi.GsGetScOdInt(m_nThNo, "OD_CONFIRM_MS", 2000);
            if (m_nOdConfirmMs < 200) m_nOdConfirmMs = 200;
            m_nOdRecheckMs = cDefApi.GsGetScOdInt(m_nThNo, "OD_RECHECK_MS", 3000);
            if (m_nOdRecheckMs < 0) m_nOdRecheckMs = 0;
            m_bOdFailEstop = (cDefApi.GsGetScOdInt(m_nThNo, "OD_FAIL_ESTOP", 1) != 0);
            m_nOdFailEstopCnt = cDefApi.GsGetScOdInt(m_nThNo, "OD_FAIL_ESTOP_CNT", 5);
            if (m_nOdFailEstopCnt < 1) m_nOdFailEstopCnt = 1;
            m_nOdReleaseMs = cDefApi.GsGetScOdInt(m_nThNo, "OD_RELEASE_MS", 5000);
            if (m_nOdReleaseMs < 1000) m_nOdReleaseMs = 1000;
        }

        #region Thread_Doing
        /*
         * 화면 표시용
         */
        #region 화면 표시용.
        private void MakeMsg(string msg, int nThGbn,
                                [CallerFilePath] string strFile = "",
                                [CallerMemberName] string strFunc = "")
        {
            try
            {
                m_frmMain.PsMsgView(msg, m_strPlc_No.ToString(), nThGbn, strFile, strFunc);
            }
            catch (Exception ex)
            {
                return;
            }
        }

        private void MakeMsg_Error(string msg, int nThGbn,
                                [CallerFilePath] string strFile = "",
                                [CallerMemberName] string strFunc = "")
        {
            try
            {
                m_frmMain.PsMsgView_Error(msg, m_strPlc_No.ToString(), nThGbn, strFile, strFunc);
                lock (cDefApp.m_LogQ[m_nThNo])
                {
                    cDefApp.m_LogQ[m_nThNo].Enqueue(new LogParam(DateTime.Now, msg));
                }
            }
            catch (Exception ex)
            {
                return;
            }
        }

        private void MakeMsg_Imp(string msg, int nThGbn,
                                [CallerFilePath] string strFile = "",
                                [CallerMemberName] string strFunc = "")
        {
            try
            {
                m_frmMain.PsMsgView_IMP(msg, m_strPlc_No.ToString(), nThGbn, strFile, strFunc);
                lock (cDefApp.m_LogQ[m_nThNo])
                {
                    cDefApp.m_LogQ[m_nThNo].Enqueue(new LogParam(DateTime.Now, msg));
                }
            }
            catch (Exception ex)
            {
                return;
            }
        }

        public void SetErrorMsg(string strMsg)
        {
            _strErrorMsg = strMsg;
            Log.Error(_strErrorMsg);
        }

        private void PicDBChange(string strDBStat)
        {
            callPicDb(m_picStatDbCn, strDBStat);
        }

        private void PicSocketChange(string strStatSocket, string strStatOp)
        {
            callPicSocket(m_picStatOp, strStatSocket, strStatOp);
        }
        #endregion
        /* 
         * 실구동용
         */
        #region
        // @.크레인 한 바퀴 시간 계측 (2026-11-11). WMS 지시 -> PLC 쓰기 지연이 어디서 나는지 보려는 것이다.
        //   읽기(ScReadStatus : PLC 읽기 + 상태 DB 저장) / CMD(SC_CMD_RQ_YN) / OD(SC_OD_RQ_YN : 지시 PLC 쓰기) 시간을
        //   30초마다 실행 폴더의 ScSlow.log 에 한 줄로 남긴다. 한 바퀴가 1초를 넘으면 그때 바로 남긴다.
        private int m_nCsN = 0, m_nCsRd = 0, m_nCsCmd = 0, m_nCsOd = 0, m_nCsMax = 0, m_nCsLast = 0;
        private static readonly object m_objCsLock = new object();

        private void ScCycleStat(int nRd, int nCmd, int nOd)
        {
            int nTot = nRd + nCmd + nOd;
            int nNow = Environment.TickCount;
            if (m_nCsLast == 0) m_nCsLast = nNow;
            m_nCsN++; m_nCsRd += nRd; m_nCsCmd += nCmd; m_nCsOd += nOd;
            if (nTot > m_nCsMax) m_nCsMax = nTot;
            string strLine = null;
            if (nTot >= 1000)
                strLine = DateTime.Now.ToString("HH:mm:ss") + " SC" + m_nThNo + " 느린 바퀴 " + nTot + " ms (읽기 " + nRd + " / CMD " + nCmd + " / OD " + nOd + ")";
            else if (unchecked(nNow - m_nCsLast) >= 30000)
            {
                strLine = DateTime.Now.ToString("HH:mm:ss") + " SC" + m_nThNo + " 30초 요약 : " + m_nCsN + "바퀴, 평균 " + ((m_nCsRd + m_nCsCmd + m_nCsOd) / m_nCsN)
                        + " ms (읽기 " + (m_nCsRd / m_nCsN) + " / CMD " + (m_nCsCmd / m_nCsN) + " / OD " + (m_nCsOd / m_nCsN) + "), 최대 " + m_nCsMax + " ms";
                m_nCsN = 0; m_nCsRd = 0; m_nCsCmd = 0; m_nCsOd = 0; m_nCsMax = 0; m_nCsLast = nNow;
            }
            if (strLine == null) return;
            try
            {
                lock (m_objCsLock)
                    System.IO.File.AppendAllText(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ScSlow.log"), strLine + Environment.NewLine);
            }
            catch { }
        }

        public void Thread_Doing(object value)
        {
            string strTitle = "[Thread_Doing]";
            try
            {
                // @.수동 절단 지시가 선 채로 (타이머 경합 등으로) 기동됐으면 바로 내려간다.
                if (m_bManualStop)
                {
                    throw new Exception("수동 절단 지시로 인한 쓰레드 종료");
                }

                MakeMsg_Imp("DB/Socket Connectting", m_nThNo);


                if (m_msQPlc.m_bSocCon == false && m_msQPlc.m_bDBOpen == false)
                {
                    // open된 포트개수 만큼 재연결
                    for (int i = 0; i <= m_nToPort - m_nFromPort; i++)
                    {
                        // @.재시도 도중 절단 지시가 서면 접속을 성립시키지 않고 바로 내려간다.
                        if (m_bManualStop) goto EXIT_LBL;

                        if (m_nCurPort > m_nToPort)
                        {
                            m_nCurPort = m_nFromPort;
                        }
                        for (int j = 0; j < m_nPortCnt; j++)
                        {
                            if (m_bManualStop) goto EXIT_LBL;

                            MakeMsg_Imp(string.Format("IP [{0}] PORT [{1}] 접속시도", m_strIp, m_nCurPort.ToString()), m_nThNo);
                            m_msQPlc.SetConfig(m_strIp, m_nCurPort, 2);

                            if (!m_msQPlc.Open(ref m_strRtnMsg))
                            {
                                SetErrorMsg("Comm" + m_nThNo + " :" + m_strRtnMsg);
                                MakeMsg_Error(m_strRtnMsg, m_nThNo);

                                //DB는 접속 되었는데 설비와 연결이 안되어 있는 경우 LOG남기기
                                if (m_msQPlc.m_bSocCon == false && m_msQPlc.m_bDBOpen == true)
                                {
                                    InsertWcsLogPgr("", "[Thread_Doing] 소켓 연결 에러");
                                }

                                m_msQPlc.Close(ref m_strRtnMsg);

                                if (j == m_nPortCnt - 1)
                                {
                                    m_nCurPort = m_nCurPort + 1;
                                }
                                m_blConnectYn = false;

                                Thread.Sleep(2000);
                                continue;
                            }
                            else
                            {
                                // ini에 현재 설정된 포트값 쓰기
                                string strCOMM = "COMM" + m_nThNo;
                                cDefApi.GsWriteCurPortToDb(m_strWh_typ, m_strEqmtTyp, m_strPlc_No, m_nCurPort);   // 2026-10-20 INI 대신 DB(EQP_MST.PLC_PORT)

                                //접속 성공 로그 남기기 
                                InsertWcsLogPgr("", "[Thread_Doing] SC 번호 : " + m_strScNo + ", 연결포트 : " + m_nCurPort + " 접속 성공");

                                //접속이 성공하거나 시도횟수를 OVER하면 빠져나간다.
                                m_blConnectYn = true;
                                break;
                            }
                        }
                        //연결이 성공하면 빠져나가기.
                        if (m_blConnectYn == true)
                        {
                            break;
                        }
                    }
                    //Thread.Sleep(5000); 
                }

               // Thread.Sleep(5000); //2000

                if (m_msQPlc.m_bSocCon == true && m_msQPlc.m_bDBOpen == true)
                {
                    IsOpen = true;
                    MakeMsg_Imp("DB login Ok!", m_nThNo);

                    // @.이 호기의 창고구분을 DB 에서 되찾는다.
                    //   INI([COMMn] WH_TYP, 없으면 [CNF])만 믿으면, P-BOX 11호기가 SQL 로
                    //   창고 20 으로 옮겨진 뒤 INI 에 WH_TYP=20 을 안 적은 현장에서
                    //   "PLC정보 변경중 Data가 없습니다" 가 나고 그 호기가 통째로 안 보인다.
                    //   SC_DATA 가 진짜 값이다. 거기 있는 대로 맞춘다.
                    ResolveWhTypFromDb();

                    while (!m_bManualStop)
                    {

                        if (cDefApp.GM_STAT_MAIN == false)
                        {
                            throw new Exception("서비스 종료됨");
                        }
                        this.m_msQPlc.IsAscii = m_frmMain.IsAscii;
                        this.m_msQPlc.IsHex = m_frmMain.IsHex;

                        int nScT0 = Environment.TickCount;
                        if (!ScReadStatus()) goto EXIT_LBL;
                        ScPendingOrderCheck();      // 수령 대기 중인 지시를 지켜본다 (2026-12-10)
                        int nScT1 = Environment.TickCount;

                        if (!SC_CMD_RQ_YN()) goto EXIT_LBL;
                        int nScT2 = Environment.TickCount;

                        if (!SC_OD_RQ_YN()) goto EXIT_LBL;
                        int nScT3 = Environment.TickCount;
                        ScCycleStat(unchecked(nScT1 - nScT0), unchecked(nScT2 - nScT1), unchecked(nScT3 - nScT2));

                        Thread.Sleep(m_nLoopSleepMs); // 2026-11-11 : 200ms -> 100ms(11-09) -> 30ms (WMS 지시 -> PLC 쓰기 지연 줄이기). 바퀴 시간은 ScSlow.log 로 본다
                    }
                }

            EXIT_LBL:
                {
                    if (m_bManualStop)
                    {
                        MakeMsg_Imp("수동 절단 지시로 통신을 해제합니다.", m_nThNo);
                        InsertWcsLogPgr("", "[Thread_Doing] 수동 절단 지시로 통신 해제 (SC " + m_strScNo + ")");

                        // @.수동 절단도 EQP_MST 통신상태를 'N' 으로 내린다.
                        //   (정상 폴링은 ScReadStatus 가 'Y' 로 유지하므로, 여기서 안 내리면
                        //    상위 시스템이 절단된 설비를 계속 접속중으로 오판한다)
                        Communication("N", m_strWh_typ, m_strEqmtTyp, m_strPlc_No);
                    }
                    SetErrorMsg("CoMM" + m_nThNo + " DB & Socket logoff!");
                    MakeMsg_Imp("DB & Socket logoff!", m_nThNo);
                }

            }
            catch (Exception ex)
            {
                MakeMsg_Error(ex.Message, m_nThNo);
            }

            IsOpen = false;
            m_msQPlc.Close(ref m_strRtnMsg);
            MakeMsg_Imp(m_strRtnMsg, m_nThNo);
            m_thThread = null;
            m_blConnectYn = false;
        }
        #endregion
        #endregion Thread_Doing

        #region[ScReadStatus] :: SC READ 후 변경 값 DB에 입력
        private bool ScReadStatus()
        {
            string strTitle = "[ScReadStatus]";

            try
            {
                byte[] byRxBuff = new byte[2000];
                int nReadLenth = 36; //D95~130
                int nReadAddress = 95; //D96부터

                /*
                 * 40개의 트랙식 읽음.
                 */
                MakeMsg(strTitle + "SC 통신", m_nThNo);

                //접속 직후 PLC측에 이전 세션이 남아 응답이 없을 수 있으므로 소켓 재접속을 포함하여 재시도한다.
                bool bReadOk = false;
                for (int nTry = 0; nTry < 3; nTry++)
                {
                    Array.Clear(byRxBuff, 0x00, byRxBuff.Length);
                    if (m_msQPlc.READ((byte)MelsecQ3E_UnitType.MELSECQ_CMD_WORD_UNIT,
                            (byte)MelsecQ3E_UnitType_DEVICE.MELSECQ_DEVICE_CODE_D,
                            nReadAddress,
                            nReadLenth,
                            ref byRxBuff))
                    {
                        bReadOk = true;
                        break;
                    }

                    //응답이 없으면 소켓만 끊었다 다시 접속하여 PLC측 잔류 세션을 정리한 후 재시도한다.
                    string strSockMsg = "";
                    m_msQPlc.ThreadStop(ref strSockMsg);
                    Thread.Sleep(300);
                    if (!m_msQPlc.Connect(ref strSockMsg))
                    {
                        break;
                    }
                    MakeMsg_Imp(strTitle + "SC 응답없음 - 소켓 재접속 후 재시도 (" + (nTry + 1) + "/3)", m_nThNo);
                }

                if (!bReadOk)
                {
                    //설비 통신상태 업데이트(N)
                    Communication("N", m_strWh_typ, m_strEqmtTyp, m_strPlc_No);

                    throw new Exception("SC 상태 READ 실패(D" + nReadAddress + " ~ " + nReadLenth + " WORD, 3회 재시도) - 소켓 재접속 시도");
                }

                // @.지시 수령 확인에 쓰는 값. 아래는 값이 바뀔 때만 풀어 보므로 여기서 읽을 때마다 넣어 둔다. (D95 부터 읽으므로 D(n) = (n - 95) * 2)
                m_nRdErrCode = (byRxBuff[21] << 8) + byRxBuff[20];     // D105
                m_nRdLuggFk1 = (byRxBuff[35] << 8) + byRxBuff[34];     // D112
                m_nRdLuggFk2 = (byRxBuff[55] << 8) + byRxBuff[54];     // D122
                Array.Copy(byRxBuff, 0, m_byRdRaw, 0, m_byRdRaw.Length);
                {
                    int nRdOnline = (byRxBuff[1] << 8) + byRxBuff[0];       // D95  1 = 온라인
                    int nRdAuto   = byRxBuff[10];                           // D100 1 = 자동
                    int nRdStatus = (byRxBuff[13] << 8) + byRxBuff[12];     // D101 0, 1 = 대기
                    int nRdActive = (byRxBuff[29] << 8) + byRxBuff[28];     // D109 1 = 액티브
                    m_bRdIdle = (nRdOnline == 1 && nRdAuto == 1 && nRdActive == 1 && (nRdStatus == 0 || nRdStatus == 1) && m_nRdErrCode == 0);
                }

                //설비 통신상태 업데이트(Y)
                Communication("Y", m_strWh_typ, m_strEqmtTyp, m_strPlc_No);

                int nReadLen = 72;

                MakeMsg("상태값 DB저장", m_nThNo);

                if (!ScDic.ContainsKey(m_nThNo))
                {
                    ScDic.Add(m_nThNo, new SCData()); //Key를 추가한다.
                }

                //최초 상태값 DIC에 넣기.
                if (ScDic[m_nThNo].ONLINE_MODE_RD == "" &&
                    ScDic[m_nThNo].AUTO_MODE_RD == "" &&
                    ScDic[m_nThNo].UCSTATUS_RD == "" &&
                    ScDic[m_nThNo].ACTIVE_MODE_RD == "" &&
                    ScDic[m_nThNo].ERR_CODE_RD == 0)
                {
                    int nSelCnt = 0;

                    strSql = "";
                    strSql += CRLF + "SELECT *                   ";
                    strSql += CRLF + "  FROM SC_DATA             ";
                    strSql += CRLF + " WHERE WH_TYP = :WH_TYP    ";
                    strSql += CRLF + "   AND PLC_NO = :PLC_NO    ";
                    strSql += CRLF + "   AND SC_NO  = :SC_NO     ";

                    m_msQPlc._pBdb.mComMain.CommandType = CommandType.Text;
                    m_msQPlc._pBdb.mComMain.Parameters.Clear();
                    m_msQPlc._pBdb.mComMain.Parameters.Add("WH_TYP", DbLang.VARCHAR, 255).Value = m_strWh_typ;
                    m_msQPlc._pBdb.mComMain.Parameters.Add("PLC_NO", DbLang.VARCHAR, 255).Value = m_strPlc_No;
                    m_msQPlc._pBdb.mComMain.Parameters.Add("SC_NO", DbLang.VARCHAR, 255).Value = m_strScNo;

                    nSelCnt = m_msQPlc._pBdb.ExcuteQry(strSql);

                    if (nSelCnt < 0)
                    {
                        MakeMsg_Error(strTitle + "최초 SC 정보 읽는 중 에러(SC_DATA)", m_nThNo);
                        return false;
                    }

                    ScDic[m_nThNo].ONLINE_MODE_RD = m_msQPlc._pBdb.mDtMain.Rows[0]["ONLINE_MODE_RD"].ToString();
                    ScDic[m_nThNo].AUTO_MODE_RD = m_msQPlc._pBdb.mDtMain.Rows[0]["AUTO_MODE_RD"].ToString();
                    ScDic[m_nThNo].UCSTATUS_RD = m_msQPlc._pBdb.mDtMain.Rows[0]["UCSTATUS_RD"].ToString();
                    ScDic[m_nThNo].ACTIVE_MODE_RD = m_msQPlc._pBdb.mDtMain.Rows[0]["ACTIVE_MODE_RD"].ToString();
                    ScDic[m_nThNo].ERR_CODE_RD = Convert.ToInt32(0 + m_msQPlc._pBdb.mDtMain.Rows[0]["ERR_CODE_RD"].ToString());
                }

                //Hexa string 값으로 가져온다.
                string strCvHexVal = BytesToHexs(byRxBuff, 0, nReadLen);

                //Conveyor상태값 또는 BCR 값이 다를 때만 Update.
                if (ScDic[m_nThNo].HEXA_SC_VALUE != strCvHexVal)
                {
                    ScDic[m_nThNo].HEXA_SC_VALUE = strCvHexVal; //Dictionary 값을 변경한다.

                    //D95
                    int nONLINE_MODE_RD = (byRxBuff[1] << 8) + byRxBuff[0]; //지상반 동작모드 ONLINE/REMOTE
                    string strONLINE_MODE_RD = Convert.ToString("" + nONLINE_MODE_RD);
                    if (ScDic[m_nThNo].ONLINE_MODE_RD != strONLINE_MODE_RD)
                    {
                        ScDic[m_nThNo].ONLINE_MODE_RD = strONLINE_MODE_RD;
                        m_blHostSendYN = true;
                    }

                    //D96~D99 사용안함
                    //D96
                    int nSC_PLT_JOB_TYP_RD = (byRxBuff[3] << 8) + byRxBuff[2]; //SC PLT 정보(오버사이즈)
                    string strSC_PLT_JOB_TYP_RD = Convert.ToString("" + nSC_PLT_JOB_TYP_RD);

                    //D97
                    int nD97 = (byRxBuff[5] << 8) + byRxBuff[4]; //SPARE 

                    //D98
                    int nD98 = (byRxBuff[7] << 8) + byRxBuff[6]; //SPARE

                    //D99
                    int nD99 = (byRxBuff[9] << 8) + byRxBuff[8]; //사용금지

                    //D100
                    int nAUTO_MODE_RD = Convert.ToInt16(byRxBuff[10]);   //SC동작모드
                    string strAUTO_MODE_RD = Convert.ToString("" + nAUTO_MODE_RD);
                    if (ScDic[m_nThNo].AUTO_MODE_RD != strAUTO_MODE_RD)
                    {
                        ScDic[m_nThNo].AUTO_MODE_RD = strAUTO_MODE_RD;
                        m_blHostSendYN = true;
                    }

                    int nSENSOR_FK_RD = Convert.ToInt16(byRxBuff[11]);   //화물유무
                    string strSENSOR_FK_RD = Convert.ToString("" + nSENSOR_FK_RD);

                    //D101
                    int nUCSTATUS_RD = (byRxBuff[13] << 8) + byRxBuff[12]; //SC동작상태
                    string strUCSTATUS_RD = Convert.ToString("" + nUCSTATUS_RD);
                    if (ScDic[m_nThNo].UCSTATUS_RD != strUCSTATUS_RD)
                    {
                        ScDic[m_nThNo].UCSTATUS_RD = strUCSTATUS_RD;
                        m_blHostSendYN = true;
                    }

                    //D102
                    int nPOS_H_RD = (byRxBuff[15] << 8) + byRxBuff[14]; //현재 주행위치
                    string strPOS_H_RD = Convert.ToString("" + nPOS_H_RD);

                    //D103
                    int nPOS_V_RD = (byRxBuff[17] << 8) + byRxBuff[16]; //현재 승강위치
                    string strPOS_V_RD = Convert.ToString("" + nPOS_V_RD);

                    //D104
                    int nFORKPOS_FK1_RD = Convert.ToInt16(byRxBuff[18]); //포크#1 위치
                    string strFORKPOS_FK1_RD = Convert.ToString("" + nFORKPOS_FK1_RD);

                    int nFORKPOS_FK2_RD = Convert.ToInt16(byRxBuff[19]); //포크#2 위치
                    string strFORKPOS_FK2_RD = Convert.ToString("" + nFORKPOS_FK2_RD);

                    //D105
                    int nERR_CODE_RD = (byRxBuff[21] << 8) + byRxBuff[20]; //에러코드
                    string strERR_CODE_RD = ((byRxBuff[21] << 8) + byRxBuff[20]).ToString("0000");

                    //D106
                    int nERR_STA_FK1_RD = Convert.ToInt16(byRxBuff[22]); //FORK#1 이중입고 여부.
                    string strERR_STA_FK1_RD = Convert.ToString("" + nERR_STA_FK1_RD);

                    int nERR_STA_FK2_RD = Convert.ToInt16(byRxBuff[23]); //FORK#1 이중입고 여부.
                    string strERR_STA_FK2_RD = Convert.ToString("" + nERR_STA_FK2_RD);

                    //int nSC_FORK2_REASS_STAT = (byRxBuff[23] >> 0) & 0x01; //FORK#2 에러발생 재지정 READY.
                    //string strSC_FORK2_REASS_STAT = Convert.ToString("" + nSC_FORK2_REASS_STAT);

                    //D107 - SKI 미사용
                    //int nCV_STN_JOB_YON1 = (byRxBuff[25] << 8) + byRxBuff[24]; //CV작업대 포크작업유무
                    //string strCV_STN_JOB_YON1 = Convert.ToString("" + nCV_STN_JOB_YON1);

                    //D108 - SKI 미사용
                    //int nCV_STN_JOB_YON2 = (byRxBuff[27] << 8) + byRxBuff[26]; //CV작업대 포크작업유무(SPARE)
                    //string strCV_STN_JOB_YON2 = Convert.ToString("" + nCV_STN_JOB_YON2);

                    //D109
                    int nACTIVE_MODE_RD = (byRxBuff[29] << 8) + byRxBuff[28]; //기상반 ACTIVE 상태
                    string strACTIVE_MODE_RD = Convert.ToString("" + nACTIVE_MODE_RD);
                    if (ScDic[m_nThNo].ACTIVE_MODE_RD != strACTIVE_MODE_RD)
                    {
                        ScDic[m_nThNo].ACTIVE_MODE_RD = strACTIVE_MODE_RD;
                        m_blHostSendYN = true;
                    }

                    //D110
                    int nCOMPLETE_RD = (byRxBuff[31] << 8) + byRxBuff[30]; //작업완료표시
                    string strCOMPLETE_RD = Convert.ToString("" + nCOMPLETE_RD);

                    //D111
                    int nJOB_TYP_RD = (byRxBuff[33] << 8) + byRxBuff[32]; //SC 작업구분
                    string strJOB_TYP_RD = Convert.ToString("" + nJOB_TYP_RD);

                    //D112
                    int nLUGG_NO_FK1_RD = (byRxBuff[35] << 8) + byRxBuff[34]; //FORK1 작업번호
                    //string strLUGG_NO_FK1_RD = Convert.ToString("" + nLUGG_NO_FK1_RD);
                    string strLUGG_NO_FK1_RD = nLUGG_NO_FK1_RD.ToString("0000");

                    //D113
                    int nSTART_BANK_FK1_RD = (byRxBuff[37] << 8) + byRxBuff[36]; //FORK1 출발지 열
                    string strSTART_BANK_FK1_RD = Convert.ToString("" + nSTART_BANK_FK1_RD);

                    //D114
                    int nSTART_BAY_FK1_RD = (byRxBuff[39] << 8) + byRxBuff[38]; //FORK1 출발지 행
                    string strSTART_BAY_FK1_RD = Convert.ToString("" + nSTART_BAY_FK1_RD);

                    //D115
                    int nSTART_LEVEL_FK1_RD = (byRxBuff[41] << 8) + byRxBuff[40]; //FORK1 출발지 단
                    string strSTART_LEVEL_FK1_RD = Convert.ToString("" + nSTART_LEVEL_FK1_RD);

                    //D116
                    int nSTART_HSPOS_FK1_RD = (byRxBuff[43] << 8) + byRxBuff[42]; //FORK1 출발지 작업대
                    string strSTART_HSPOS_FK1_RD = Convert.ToString("" + nSTART_HSPOS_FK1_RD);

                    //D117
                    int nDEST_BANK_FK1_RD = (byRxBuff[45] << 8) + byRxBuff[44]; //FORK1 도착지 열
                    string strDEST_BANK_FK1_RD = Convert.ToString("" + nDEST_BANK_FK1_RD);

                    //D118
                    int nDEST_BAY_FK1_RD = (byRxBuff[47] << 8) + byRxBuff[46]; //FORK1 도착지 행
                    string strDEST_BAY_FK1_RD = Convert.ToString("" + nDEST_BAY_FK1_RD);

                    //D119
                    int nDEST_LEVEL_FK1_RD = (byRxBuff[49] << 8) + byRxBuff[48]; //FORK1 도착지 단
                    string strDEST_LEVEL_FK1_RD = Convert.ToString("" + nDEST_LEVEL_FK1_RD);

                    //D120
                    int nDEST_HSPOS_FK1_RD = (byRxBuff[51] << 8) + byRxBuff[50]; //FORK1 도착지 작업대
                    string strDEST_HSPOS_FK1_RD = Convert.ToString("" + nDEST_HSPOS_FK1_RD);

                    //D121
                    int nUSE_FK_RD = (byRxBuff[53] << 8) + byRxBuff[52]; //???
                    string strUSE_FK_RD = Convert.ToString("" + nUSE_FK_RD);

                    //D122
                    int nLUGG_NO_FK2_RD = (byRxBuff[55] << 8) + byRxBuff[54]; //FORK2 작업번호
                    //string strLUGG_NO_FK2_RD = Convert.ToString("" + nLUGG_NO_FK2_RD);
                    string strLUGG_NO_FK2_RD = nLUGG_NO_FK2_RD.ToString("0000");

                    //D123
                    int nSTART_BANK_FK2_RD = (byRxBuff[57] << 8) + byRxBuff[56]; //FORK2 출발지 열
                    string strSTART_BANK_FK2_RD = Convert.ToString("" + nSTART_BANK_FK2_RD);

                    //D124
                    int nSTART_BAY_FK2_RD = (byRxBuff[59] << 8) + byRxBuff[58]; //FORK2 출발지 행
                    string strSTART_BAY_FK2_RD = Convert.ToString("" + nSTART_BAY_FK2_RD);

                    //D125
                    int nSTART_LEVEL_FK2_RD = (byRxBuff[61] << 8) + byRxBuff[60]; //FORK2 출발지 단
                    string strSTART_LEVEL_FK2_RD = Convert.ToString("" + nSTART_LEVEL_FK2_RD);

                    //D126
                    int nSTART_HSPOS_FK2_RD = (byRxBuff[63] << 8) + byRxBuff[62]; //FORK2 출발지 작업대
                    string strSTART_HSPOS_FK2_RD = Convert.ToString("" + nSTART_HSPOS_FK2_RD);

                    //D127
                    int nDEST_BANK_FK2_RD = (byRxBuff[65] << 8) + byRxBuff[64]; //FORK2 도착지 열
                    string strDEST_BANK_FK2_RD = Convert.ToString("" + nDEST_BANK_FK2_RD);

                    //D128
                    int nDEST_BAY_FK2_RD = (byRxBuff[67] << 8) + byRxBuff[66]; //FORK2 도착지 행
                    string strDEST_BAY_FK2_RD = Convert.ToString("" + nDEST_BAY_FK2_RD);

                    //D129
                    int nDEST_LEVEL_FK2_RD = (byRxBuff[69] << 8) + byRxBuff[68]; //FORK2 도착지 단
                    string strDEST_LEVEL_FK2_RD = Convert.ToString("" + nDEST_LEVEL_FK2_RD);

                    //D130
                    int nDEST_HSPOS_FK2_RD = (byRxBuff[71] << 8) + byRxBuff[70]; //FORK2 도착지 작업대
                    string strDEST_HSPOS_FK2_RD = Convert.ToString("" + nDEST_HSPOS_FK2_RD);

                    //에러코드가 있고 전에 에러코드와 다를때만.
                    if (ScDic[m_nThNo].ERR_CODE_RD != nERR_CODE_RD)
                    {
                        //에러 이력 남기기
                        if (!InsertEQMT_ERR_LOG(m_strWh_typ, m_strEqmtTyp, m_strMcNo, strERR_CODE_RD, strLUGG_NO_FK1_RD))
                        {
                            return false;
                        }

                        //에러코드를 SET한다.
                        ScDic[m_nThNo].ERR_CODE_RD = nERR_CODE_RD;
                        m_blHostErrSendYN = true;
                    }

                    //TRACK정보 UPDATE.
                    
                    if (!UpdateSC_DATA(strONLINE_MODE_RD       
                                       ,strAUTO_MODE_RD      
                                       ,strSENSOR_FK_RD      
                                       ,strUCSTATUS_RD       
                                       ,strPOS_H_RD          
                                       ,strPOS_V_RD          
                                       ,strFORKPOS_FK1_RD    
                                       ,strFORKPOS_FK2_RD    
                                       ,strERR_CODE_RD       
                                       ,strERR_STA_FK1_RD    
                                       ,strERR_STA_FK2_RD    
                                       ,strACTIVE_MODE_RD    
                                       ,strCOMPLETE_RD       
                                       ,strJOB_TYP_RD        
                                       ,strLUGG_NO_FK1_RD    
                                       ,strSTART_BANK_FK1_RD 
                                       ,strSTART_HSPOS_FK1_RD
                                       ,strDEST_BANK_FK1_RD  
                                       ,strDEST_HSPOS_FK1_RD 
                                       ,strUSE_FK_RD         
                                       ,strLUGG_NO_FK2_RD    
                                       ,strSTART_BANK_FK2_RD 
                                       ,strSTART_HSPOS_FK2_RD
                                       ,strDEST_BANK_FK2_RD  
                                       ,strDEST_HSPOS_FK2_RD 
                                       ,strSTART_BAY_FK1_RD  
                                       ,strSTART_LEVEL_FK1_RD
                                       ,strSTART_BAY_FK2_RD  
                                       ,strSTART_LEVEL_FK2_RD
                                       ,strDEST_BAY_FK1_RD   
                                       ,strDEST_LEVEL_FK1_RD 
                                       ,strDEST_BAY_FK2_RD   
                                       ,strDEST_LEVEL_FK2_RD
                                       , strSC_PLT_JOB_TYP_RD))
                    {
                        m_blHostSendYN = false;
                        m_blHostErrSendYN = false;
                        return false;
                    }
                }
                m_blHostSendYN = false;
                m_blHostErrSendYN = false;
                //설비 통신상태 업데이트
                Communication("Y", m_strWh_typ, m_strEqmtTyp, m_strPlc_No);

                // @.0203(지상반 수신 데이터 중 작업대 용도 이상)이 새로 뜬 순간의 상황을 남긴다. (2026-12-10)
                if (m_nRdErrCode == 203 && m_nDiagPrevErr != 203)
                    LogErr0203();
                m_nDiagPrevErr = m_nRdErrCode;
            }
            catch (Exception ex)
            {
                //EQP_MST에 CONNECTION = 'N' 업데이트
                Communication("N", m_strWh_typ, m_strEqmtTyp, m_strPlc_No);
                //LOG남기기
                InsertWcsLogPgr(m_strScNo, strTitle + " SC_NO : [" + m_strScNo + "] 데이터 읽기 중 에러");

                //화면표시
                SetErrorMsg("Comm" + m_nThNo + strTitle + "Exception Error" + ex.Message);
                MakeMsg_Error(strTitle + m_strScNo + "Exception Error" + ex.Message, m_nThNo);

                m_blHostSendYN = false;
                m_blHostErrSendYN = false;
                return false;
            }
            return true;
        }
        #endregion

        #region [SC_CMD_RQ_YN] :: SC_DATA에서 CMD_RQ_YN = 'Y'인거 찾아서 CMD 별 수행
        private bool SC_CMD_RQ_YN()
        {
            string strTitle = "[SC_CMD_RQ_YN]";

            try
            {
                byte[] byTxBuff = new byte[1000];

                int nUpdCount = 0;

                //요청 조회
                strSql = "";
                strSql += CRLF + "SELECT SD.*                                          ";
                strSql += CRLF + "  FROM SC_DATA SD                                    ";
                strSql += CRLF + " WHERE SD.WH_TYP = :WH_TYP                           ";
                strSql += CRLF + "   AND SD.PLC_NO = :PLC_NO                           ";
                strSql += CRLF + "   AND SD.SC_NO  = :SC_NO                            ";
                strSql += CRLF + "   AND SD.CMD_RQ_YN = 'Y'                            ";

                m_msQPlc._pBdb.mComMain.CommandType = CommandType.Text;
                m_msQPlc._pBdb.mComMain.Parameters.Clear();
                m_msQPlc._pBdb.mComMain.Parameters.Add("WH_TYP", DbLang.VARCHAR, 255).Value = m_strWh_typ;
                m_msQPlc._pBdb.mComMain.Parameters.Add("PLC_NO", DbLang.VARCHAR, 255).Value = m_strPlc_No;
                m_msQPlc._pBdb.mComMain.Parameters.Add("SC_NO", DbLang.VARCHAR, 255).Value = m_strScNo;

                nUpdCount = m_msQPlc._pBdb.ExcuteQry(strSql);

                if (nUpdCount < 0)
                {
                    MakeMsg_Error(strTitle + "SC정보 읽는 중 에러(SC_DATA)", m_nThNo);
                    return false;
                }


                for (int nRows = 0; nRows < nUpdCount; nRows++)
                {
                    string strWriteMsg = "";

                    //변수설정
                    string strCMD_RQ_ID = Convert.ToString("" + m_msQPlc._pBdb.mDtMain.Rows[nRows]["CMD_RQ_ID"]);


                    int nODVal = 0;
                    int nWriteLen = 0;
                    int nWriteAddr = 0;
                    Array.Clear(byTxBuff, 0, byTxBuff.Length);

                    switch (strCMD_RQ_ID)
                    {
                        //비상정지.
                        case "EMERGENCY":
                            nODVal = 1;
                            nWriteLen = 1;
                            nWriteAddr = 199;
                            byTxBuff[0] = (byte)(nODVal >> 0);
                            byTxBuff[1] = (byte)(nODVal >> 8);

                            strWriteMsg = "EMERGENCY 명령";
                            break;

                        //ACTIVE
                        case "ACTIVE":
                            nODVal = 2;
                            nWriteLen = 1;
                            nWriteAddr = 199;
                            byTxBuff[0] = (byte)(nODVal >> 0);
                            byTxBuff[1] = (byte)(nODVal >> 8);

                            strWriteMsg = "ACTIVE 명령";
                            break;
                        ////CALLTOHOME
                        //case "CTH":
                        //    nODVal = 2;
                        //    nWriteLen = 1;
                        //    nWriteAddr = 199;
                        //    byTxBuff[0] = (byte)(nODVal >> 0);
                        //    byTxBuff[1] = (byte)(nODVal >> 8);

                        //    strWriteMsg = "CALLTOHOME 명령";
                        //    break;
                        //PAUSE
                        case "PAUSE":
                            nODVal = 4;
                            nWriteLen = 1;
                            nWriteAddr = 199;
                            byTxBuff[0] = (byte)(nODVal >> 0);
                            byTxBuff[1] = (byte)(nODVal >> 8);

                            strWriteMsg = "PAUSE 명령";
                            break;

                        //ERROR RESET
                        case "RESET":
                            nODVal = 8;
                            nWriteLen = 1;
                            nWriteAddr = 199;
                            byTxBuff[0] = (byte)(nODVal >> 0);
                            byTxBuff[1] = (byte)(nODVal >> 8);

                            strWriteMsg = "ERROR RESET 명령";
                            break;

                        //FORK DATA 삭제.
                        case "DELFK1":
                            //1번 포크만
                            nODVal = 16;
                            nWriteLen = 1;
                            nWriteAddr = 199;
                            strWriteMsg = "FORK#1 DATA삭제 명령";
                            byTxBuff[0] = (byte)(nODVal >> 0);
                            byTxBuff[1] = (byte)(nODVal >> 8);
                            break;

                        case "DELFK2":
                            //2번 포크만
                            nODVal = 32;
                            nWriteLen = 1;
                            nWriteAddr = 199;
                            strWriteMsg = "FORK#2 DATA삭제 명령";
                            byTxBuff[0] = (byte)(nODVal >> 0);
                            byTxBuff[1] = (byte)(nODVal >> 8);
                            break;

                        case "DELFK12":
                            //양쪽 포크만
                            nODVal = 64;
                            nWriteLen = 1;
                            nWriteAddr = 199;
                            strWriteMsg = "FORK#1,2 DATA삭제 명령";
                            byTxBuff[0] = (byte)(nODVal >> 0);
                            byTxBuff[1] = (byte)(nODVal >> 8);
                            break;

                        //지상반 ONLINE
                        case "ONL":
                            nODVal = 128;
                            nWriteLen = 1;
                            nWriteAddr = 199;
                            byTxBuff[0] = (byte)(nODVal >> 0);
                            byTxBuff[1] = (byte)(nODVal >> 8);
                            strWriteMsg = "지상반 ONLINE 명령";
                            break;

                        //지상반 OFFLINE
                        case "OFL":
                            nODVal = 256;
                            nWriteLen = 1;
                            nWriteAddr = 199;
                            byTxBuff[0] = (byte)(nODVal >> 0);
                            byTxBuff[1] = (byte)(nODVal >> 8);
                            strWriteMsg = "지상반 OFFLINE 명령";
                            break;

                        //지상반 REMOTE
                        case "REM":
                            nODVal = 512;
                            nWriteLen = 1;
                            nWriteAddr = 199;
                            byTxBuff[0] = (byte)(nODVal >> 0);
                            byTxBuff[1] = (byte)(nODVal >> 8);
                            strWriteMsg = "지상반 REMOTE 명령";
                            break;

                        //지상반 ERROR
                        case "GRE":
                            nODVal = 1024;
                            nWriteLen = 1;
                            nWriteAddr = 199;
                            byTxBuff[0] = (byte)(nODVal >> 0);
                            byTxBuff[1] = (byte)(nODVal >> 8);
                            strWriteMsg = "지상반 ERROR 명령";
                            break;
                        case "FCMP":
                            //ㅇ로그 남기기
                            m_strLogMsg = strTitle + " SC_NO : [" + m_strScNo + "] CMD_RQ_ID : [" + strCMD_RQ_ID + "] 클라이언트 명령 실행.";
                            if (!InsertWcsLogPgr(m_strScNo, m_strLogMsg))
                            {
                                return false;
                            }
                            return true;
                        default:
                            /*
                             * @.모르는 명령은 로그만 남기고 끝냈는데, 그러면 CMD_RQ_YN 이
                             *   Y 로 남아 다음 주기에 또 걸린다. 같은 로그가 쌓이고,
                             *   뒤이어 누른 다른 버튼도 이 자리에 막힌다.
                             *   사유는 남기되 요청은 내려 준다.
                             */
                            m_strLogMsg = strTitle + " SC_NO : [" + m_strScNo + "] CMD_RQ_ID : [" + strCMD_RQ_ID + "] 정의되지 않은 CMD. 요청을 내린다.";
                            if (!InsertWcsLogPgr(m_strScNo, m_strLogMsg))
                            {
                                return false;
                            }
                            UpdateSC_CMD_RQ_YN(strCMD_RQ_ID);
                            return true;
                    }

                    //쓸 내용 및 메세지 표시.
                    MakeMsg_Imp(strTitle + strWriteMsg, m_nThNo);

                    if (m_msQPlc.WRITE((byte)MelsecQ3E_UnitType.MELSECQ_CMD_WORD_UNIT,
                                                       (byte)MelsecQ3E_UnitType_DEVICE.MELSECQ_DEVICE_CODE_D,
                                                       nWriteAddr,
                                                       nWriteLen,
                                                       byTxBuff) == false)
                    {
                        if (this.m_msQPlc.IsHex)
                        {
                            MakeMsg_Error(strTitle + "SC정보변경요청 SEND [" + m_msQPlc.SndHexString + "]", m_nThNo);
                            MakeMsg_Error(strTitle + "SC정보변경요청 RECEIVE [" + m_msQPlc.RcvHexString + "]", m_nThNo);
                        }
                        if (this.m_msQPlc.IsAscii)
                        {
                            MakeMsg_Error(strTitle + "SC정보변경요청 SEND [" + m_msQPlc.SndAsciiString + "]", m_nThNo);
                            MakeMsg_Error(strTitle + "SC정보변경요청 RECEIVE [" + m_msQPlc.RcvAsciiString + "]", m_nThNo);
                        }

                        m_strLogMsg = strTitle + " SC_NO : [" + m_strScNo + "] CMD_RQ_ID : [" + strCMD_RQ_ID + "] 커맨드 지시 실패";
                        if (!InsertWcsLogPgr(m_strScNo, m_strLogMsg))
                        {
                            return false;
                        }

                        return false;
                    }
                    if (this.m_msQPlc.IsHex)
                    {
                        MakeMsg_Imp(strTitle + "SC정보변경요청 SEND [" + m_msQPlc.SndHexString + "]", m_nThNo);
                        MakeMsg_Imp(strTitle + "SC정보변경요청 RECEIVE [" + m_msQPlc.RcvHexString + "]", m_nThNo);
                    }
                    if (this.m_msQPlc.IsAscii)
                    {
                        MakeMsg_Imp(strTitle + "SC정보변경요청 SEND [" + m_msQPlc.SndAsciiString + "]", m_nThNo);
                        MakeMsg_Imp(strTitle + "SC정보변경요청 RECEIVE [" + m_msQPlc.RcvAsciiString + "]", m_nThNo);
                    }

                    //성공 로그 남기기
                    m_strLogMsg = strTitle + " SC_NO : [" + m_strScNo + "] CMD_RQ_ID : [" + strCMD_RQ_ID + "] 커맨드 지시 성공";
                    if (!InsertWcsLogPgr(m_strScNo, m_strLogMsg))
                    {
                        return false;
                    }


                    //CMD_RQ_YN = 'N' 업데이트
                    if (!UpdateSC_CMD_RQ_YN(strCMD_RQ_ID))
                    {
                        return false;
                    }


                }

                return true;
            }
            catch (Exception ex)
            {
                string msg = strTitle + " " + ex.Message;
                SetErrorMsg("Comm" + m_nThNo + ex.Message);
                MakeMsg_Error(ex.Message, m_nThNo);
                InsertWcsLogPgr(m_strScNo, msg);
                return false;
            }
        }
        #endregion

        #region [SC_OD_RQ_YN] :: SC_DATA에서 OD_RQ_YN = 'Y'인거 찾아서 SC 지시
        public bool SC_OD_RQ_YN()
        {
            string strTitle = "[SC_OD_RQ_YN]";

            try
            {
                byte[] byTxBuff = new byte[1000];

                int nUpdCount = 0;
                string strWriteMsg = "";

                //요청 조회
                strSql = "";
                strSql += CRLF + "SELECT SD.*                                          ";
                strSql += CRLF + "  FROM SC_DATA SD                                    ";
                strSql += CRLF + " WHERE SD.WH_TYP = :WH_TYP                           ";
                strSql += CRLF + "   AND SD.PLC_NO = :PLC_NO                           ";
                strSql += CRLF + "   AND SD.SC_NO  = :SC_NO                            ";
                strSql += CRLF + "   AND SD.OD_RQ_YN = 'Y'                             ";

                m_msQPlc._pBdb.mComMain.CommandType = CommandType.Text;
                m_msQPlc._pBdb.mComMain.Parameters.Clear();
                m_msQPlc._pBdb.mComMain.Parameters.Add("WH_TYP", DbLang.VARCHAR, 255).Value = m_strWh_typ;
                m_msQPlc._pBdb.mComMain.Parameters.Add("PLC_NO", DbLang.VARCHAR, 255).Value = m_strPlc_No;
                m_msQPlc._pBdb.mComMain.Parameters.Add("SC_NO", DbLang.VARCHAR, 255).Value = m_strScNo;


                nUpdCount = m_msQPlc._pBdb.ExcuteQry(strSql);

                if (nUpdCount < 0)
                {
                    MakeMsg_Error(strTitle + "SC 정보 읽는 중 에러(SC_DATA)", m_nThNo);
                    return false;
                }


                for (int nRows = 0; nRows < nUpdCount; nRows++)
                {
                    int n_JOB_TYP_OD = Convert.ToInt32(0 + m_msQPlc._pBdb.mDtMain.Rows[nRows]["JOB_TYP_OD"].ToString());
                    int n_LUGG_NO_FK1_OD = Convert.ToInt32(0 + m_msQPlc._pBdb.mDtMain.Rows[nRows]["LUGG_NO_FK1_OD"].ToString());
                    string str_LUGG_NO_FK1_OD = n_LUGG_NO_FK1_OD.ToString("0000");
                    int n_START_BANK_FK1_OD = Convert.ToInt32(0 + m_msQPlc._pBdb.mDtMain.Rows[nRows]["START_BANK_FK1_OD"].ToString());
                    // @.크레인에는 1(왼쪽) / 2(오른쪽) 로 접어 보낸다.
                    n_START_BANK_FK1_OD = GfSideOfBank(n_START_BANK_FK1_OD);
                    int n_START_BAY_FK1_OD = Convert.ToInt32(0 + m_msQPlc._pBdb.mDtMain.Rows[nRows]["START_BAY_FK1_OD"].ToString());
                    int n_START_LEVEL_FK1_OD = Convert.ToInt32(0 + m_msQPlc._pBdb.mDtMain.Rows[nRows]["START_LEVEL_FK1_OD"].ToString());
                    int n_START_HSPOS_FK1_OD = Convert.ToInt32(0 + m_msQPlc._pBdb.mDtMain.Rows[nRows]["START_HSPOS_FK1_OD"].ToString());
                    int n_DEST_BANK_FK1_OD = Convert.ToInt32(0 + m_msQPlc._pBdb.mDtMain.Rows[nRows]["DEST_BANK_FK1_OD"].ToString());
                    // @.크레인에는 1(왼쪽) / 2(오른쪽) 로 접어 보낸다.
                    n_DEST_BANK_FK1_OD = GfSideOfBank(n_DEST_BANK_FK1_OD);
                    int n_DEST_BAY_FK1_OD = Convert.ToInt32(0 + m_msQPlc._pBdb.mDtMain.Rows[nRows]["DEST_BAY_FK1_OD"].ToString());
                    int n_DEST_LEVEL_FK1_OD = Convert.ToInt32(0 + m_msQPlc._pBdb.mDtMain.Rows[nRows]["DEST_LEVEL_FK1_OD"].ToString());
                    int n_DEST_HSPOS_FK1_OD = Convert.ToInt32(0 + m_msQPlc._pBdb.mDtMain.Rows[nRows]["DEST_HSPOS_FK1_OD"].ToString());
                    int n_USE_FK_OD = Convert.ToInt32(0 + m_msQPlc._pBdb.mDtMain.Rows[nRows]["USE_FK_OD"].ToString());
                    int n_LUGG_NO_FK2_OD = Convert.ToInt32(0 + m_msQPlc._pBdb.mDtMain.Rows[nRows]["LUGG_NO_FK2_OD"].ToString());
                    string str_LUGG_NO_FK2_OD = n_LUGG_NO_FK2_OD.ToString("0000");

                    /*
                     * @.같은 지시를 PLC 에 두 번 쓰지 않는다. (2026-11-23)
                     *
                     *   순서는 PLC 쓰기 -> 로그 저장 -> OD_RQ_YN = 'N' 이다. 2026-11-23 현장에서 DB 서버 디스크가 가득 차
                     *   로그 저장이 실패하자 여기서 그대로 돌아가 OD_RQ_YN 이 'Y' 로 남았고, 다음 바퀴에 같은 지시를
                     *   크레인에 또 썼다. 크레인은 이미 그 지시로 움직이는 중이라 "수신데이터 OVERWRITE"(0144) 로 섰다.
                     *   (904호기 작업 1994, 910호기 작업 5835. 지시 2 ~ 5초 뒤 에러)
                     *
                     *   PLC 에 쓴 지시를 기억해 두고, 같은 지시가 아직 'Y' 로 남아 있으면 PLC 에는 다시 쓰지 않고
                     *   DB 표시만 다시 시도한다. 표시에 성공하면 기억을 지운다.
                     */
                    string strOdKey = "";
                    {
                        string[] astrKeyCol = { "JOB_TYP_OD", "LUGG_NO_FK1_OD", "START_BANK_FK1_OD", "START_BAY_FK1_OD", "START_LEVEL_FK1_OD", "START_HSPOS_FK1_OD",
                                                "DEST_BANK_FK1_OD", "DEST_BAY_FK1_OD", "DEST_LEVEL_FK1_OD", "DEST_HSPOS_FK1_OD",
                                                "LUGG_NO_FK2_OD", "START_BANK_FK2_OD", "START_BAY_FK2_OD", "START_LEVEL_FK2_OD", "START_HSPOS_FK2_OD",
                                                "DEST_BANK_FK2_OD", "DEST_BAY_FK2_OD", "DEST_LEVEL_FK2_OD", "DEST_HSPOS_FK2_OD" };
                        for (int nKey = 0; nKey < astrKeyCol.Length; nKey++)
                            strOdKey += (m_msQPlc._pBdb.mDtMain.Columns.Contains(astrKeyCol[nKey]) ? m_msQPlc._pBdb.mDtMain.Rows[nRows][astrKeyCol[nKey]].ToString().Trim() : "") + "|";
                    }
                    if (m_strOdSentKey != "" && m_strOdSentKey == strOdKey)
                    {
                        MakeMsg_Imp(strTitle + " SC_NO : [" + m_strScNo + "] 작업번호 : [" + str_LUGG_NO_FK1_OD + "] 는 이미 PLC 에 쓴 지시다. 다시 쓰지 않고 DB 표시만 다시 한다.", m_nThNo);
                        // @.수령 확인을 끝내지 못하고 여기로 왔으면(확인 도중 통신이 끊김) 방금 읽은 값으로 가린다. (2026-12-08)
                        if (m_nOdSentResult == 0)
                            m_nOdSentResult = OdTaken(n_USE_FK_OD, n_LUGG_NO_FK1_OD, n_LUGG_NO_FK2_OD) ? 1 : 2;
                        if (m_nOdSentResult == 2)
                        {
                            if (UpdateSC_OD_REJECT())
                                m_strOdSentKey = "";
                            return true;
                        }
                        if (UpdateSC_OD_RQ_YN(str_LUGG_NO_FK1_OD, str_LUGG_NO_FK2_OD))
                            m_strOdSentKey = "";
                        return true;
                    }

                    /*
                     * @.쓰기가 실패했던 지시면 다시 쓰기 전에 크레인이 이미 받았는지 본다. (2026-12-08)
                     *
                     *   기존 ECS 는 쓰기가 실패해도 3초 뒤 D112 가 지시한 번호면 "전송 실패 하였으나 설비가 구동하므로" 성공으로 처리했다.
                     *   여기서는 쓰기가 실패하면 통신을 끊고 다시 붙은 뒤 이 자리로 온다. 그 사이 크레인이 그 지시로 움직이고 있는데
                     *   같은 지시를 또 쓰면 크레인이 "수신데이터 OVERWRITE"(0144) 로 선다.
                     *   작업번호 없는 지시(홈복귀)는 가릴 수 없으므로 전처럼 다시 쓴다.
                     */
                    if (m_strOdTriedKey != "" && m_strOdTriedKey == strOdKey)
                    {
                        m_strOdTriedKey = "";
                        if (m_bOdConfirm && (n_LUGG_NO_FK1_OD != 0 || n_LUGG_NO_FK2_OD != 0)
                            && m_nRdErrCode == 0 && OdTaken(n_USE_FK_OD, n_LUGG_NO_FK1_OD, n_LUGG_NO_FK2_OD))
                        {
                            m_strLogMsg = strTitle + " SC_NO : [" + m_strScNo + "], 작업번호 : [" + str_LUGG_NO_FK1_OD + "], 쓰기는 실패했으나 크레인이 지시를 받았다. 다시 쓰지 않는다. " + OdRdText();
                            MakeMsg_Imp(m_strLogMsg, m_nThNo);
                            InsertWcsLogPgr(m_strScNo, m_strLogMsg);
                            m_strOdSentKey = strOdKey;
                            m_nOdSentResult = 1;
                            m_nOdFailCount = 0;
                            if (UpdateSC_OD_RQ_YN(str_LUGG_NO_FK1_OD, str_LUGG_NO_FK2_OD))
                                m_strOdSentKey = "";
                            return true;
                        }
                    }
                    int n_START_BANK_FK2_OD = Convert.ToInt32(0 + m_msQPlc._pBdb.mDtMain.Rows[nRows]["START_BANK_FK2_OD"].ToString());
                    // @.크레인에는 1(왼쪽) / 2(오른쪽) 로 접어 보낸다.
                    n_START_BANK_FK2_OD = GfSideOfBank(n_START_BANK_FK2_OD);
                    int n_START_BAY_FK2_OD = Convert.ToInt32(0 + m_msQPlc._pBdb.mDtMain.Rows[nRows]["START_BAY_FK2_OD"].ToString());
                    int n_START_LEVEL_FK2_OD = Convert.ToInt32(0 + m_msQPlc._pBdb.mDtMain.Rows[nRows]["START_LEVEL_FK2_OD"].ToString());
                    int n_START_HSPOS_FK2_OD = Convert.ToInt32(0 + m_msQPlc._pBdb.mDtMain.Rows[nRows]["START_HSPOS_FK2_OD"].ToString());
                    int n_DEST_BANK_FK2_OD = Convert.ToInt32(0 + m_msQPlc._pBdb.mDtMain.Rows[nRows]["DEST_BANK_FK2_OD"].ToString());
                    // @.크레인에는 1(왼쪽) / 2(오른쪽) 로 접어 보낸다.
                    n_DEST_BANK_FK2_OD = GfSideOfBank(n_DEST_BANK_FK2_OD);
                    int n_DEST_BAY_FK2_OD = Convert.ToInt32(0 + m_msQPlc._pBdb.mDtMain.Rows[nRows]["DEST_BAY_FK2_OD"].ToString());
                    int n_DEST_LEVEL_FK2_OD = Convert.ToInt32(0 + m_msQPlc._pBdb.mDtMain.Rows[nRows]["DEST_LEVEL_FK2_OD"].ToString());
                    int n_DEST_HSPOS_FK2_OD = Convert.ToInt32(0 + m_msQPlc._pBdb.mDtMain.Rows[nRows]["DEST_HSPOS_FK2_OD"].ToString());
                    int n_SC_FIRE_OD = Convert.ToInt32(0 + m_msQPlc._pBdb.mDtMain.Rows[nRows]["SC_FIRE_OD"].ToString()); //중국 SKI사용
                    int n_SC_PLT_JOB_TYP_OD = Convert.ToInt32(0 + m_msQPlc._pBdb.mDtMain.Rows[nRows]["SC_PLT_JOB_TYP_OD"].ToString()); //


                    strWriteMsg = "FORK#1,2 작업지시 ";

                    int nWriteLen = 29;
                    int nWriteAddr = 171;

                    //작업구분[D171][01:입고, 02:출고, 03:직출고, 04:재배치, 05:홈복귀][
                    byTxBuff[0] = (byte)(n_JOB_TYP_OD >> 0);
                    byTxBuff[1] = (byte)(n_JOB_TYP_OD >> 8);
                    strWriteMsg += "SC_JOB_TYP [" + n_JOB_TYP_OD + "] ";

                    //포크#1작업번호[D172]
                    byTxBuff[2] = (byte)(n_LUGG_NO_FK1_OD >> 0);
                    byTxBuff[3] = (byte)(n_LUGG_NO_FK1_OD >> 8);
                    strWriteMsg += "SC_FORK1_LUG_NO [" + n_LUGG_NO_FK1_OD + "] ";

                    //포크#1출발지 열(Bank)[D173]
                    byTxBuff[4] = (byte)(n_START_BANK_FK1_OD >> 0);
                    byTxBuff[5] = (byte)(n_START_BANK_FK1_OD >> 8);
                    strWriteMsg += "SC_FORK1_FROM_BANK [" + n_START_BANK_FK1_OD + "] ";

                    //포크#1출발지 행(Bay)[D174]
                    byTxBuff[6] = (byte)(n_START_BAY_FK1_OD >> 0);
                    byTxBuff[7] = (byte)(n_START_BAY_FK1_OD >> 8);
                    strWriteMsg += "SC_FORK1_FROM_BAY [" + n_START_BAY_FK1_OD + "] ";

                    //포크#1출발지 단(Level)[D175]
                    byTxBuff[8] = (byte)(n_START_LEVEL_FK1_OD >> 0);
                    byTxBuff[9] = (byte)(n_START_LEVEL_FK1_OD >> 8);
                    strWriteMsg += "SC_FORK1_FROM_LEV [" + n_START_LEVEL_FK1_OD + "] ";

                    //포크#1출발지 작업대[D176]
                    byTxBuff[10] = (byte)(n_START_HSPOS_FK1_OD >> 0);
                    byTxBuff[11] = (byte)(n_START_HSPOS_FK1_OD >> 8);
                    strWriteMsg += "SC_FORK1_FROM_SITE [" + n_START_HSPOS_FK1_OD + "] ";

                    //포크#1도착지 열(Bank)[D177]
                    byTxBuff[12] = (byte)(n_DEST_BANK_FK1_OD >> 0);
                    byTxBuff[13] = (byte)(n_DEST_BANK_FK1_OD >> 8);
                    strWriteMsg += "SC_FORK1_TO_BANK [" + n_DEST_BANK_FK1_OD + "] ";

                    //포크#1도착지 행(Bay)[D178]
                    byTxBuff[14] = (byte)(n_DEST_BAY_FK1_OD >> 0);
                    byTxBuff[15] = (byte)(n_DEST_BAY_FK1_OD >> 8);
                    strWriteMsg += "SC_FORK1_TO_BAY [" + n_DEST_BAY_FK1_OD + "] ";

                    //포크#1도착지 단(Level)[D179]
                    byTxBuff[16] = (byte)(n_DEST_LEVEL_FK1_OD >> 0);
                    byTxBuff[17] = (byte)(n_DEST_LEVEL_FK1_OD >> 8);
                    strWriteMsg += "SC_FORK1_TO_LEV [" + n_DEST_LEVEL_FK1_OD + "] ";

                    //포크#1도착지 작업대[D180]
                    byTxBuff[18] = (byte)(n_DEST_HSPOS_FK1_OD >> 0);
                    byTxBuff[19] = (byte)(n_DEST_HSPOS_FK1_OD >> 8);
                    strWriteMsg += "SC_FORK1_TO_SITE [" + n_DEST_HSPOS_FK1_OD + "] ";

                    //포크사용 구분[D181] [0:포크#1만 사용, 1:포크#1~포크#2 동시사용, 2:포크#2만 사용 ]
                    byTxBuff[20] = (byte)(n_USE_FK_OD >> 0);
                    byTxBuff[21] = (byte)(n_USE_FK_OD >> 8);
                    strWriteMsg += "FORK사용구분 [1] ";

                    //포크#2작업번호[D182]
                    byTxBuff[22] = (byte)(n_LUGG_NO_FK2_OD >> 0);
                    byTxBuff[23] = (byte)(n_LUGG_NO_FK2_OD >> 8);
                    strWriteMsg += "SC_FORK2_LUG_NO [" + n_LUGG_NO_FK2_OD + "] ";

                    //포크#2출발지 열(Bank)[D183]
                    byTxBuff[24] = (byte)(n_START_BANK_FK2_OD >> 0);
                    byTxBuff[25] = (byte)(n_START_BANK_FK2_OD >> 8);
                    strWriteMsg += "SC_FORK2_FROM_BANK [" + n_START_BANK_FK2_OD + "] ";

                    //포크#2출발지 행(Bay)[D184]
                    byTxBuff[26] = (byte)(n_START_BAY_FK2_OD >> 0);
                    byTxBuff[27] = (byte)(n_START_BAY_FK2_OD >> 8);
                    strWriteMsg += "SC_FORK2_FROM_BAY [" + n_START_BAY_FK2_OD + "] ";

                    //포크#2출발지 단(Level)[D185]
                    byTxBuff[28] = (byte)(n_START_LEVEL_FK2_OD >> 0);
                    byTxBuff[29] = (byte)(n_START_LEVEL_FK2_OD >> 8);
                    strWriteMsg += "SC_FORK2_FROM_LEV [" + n_START_LEVEL_FK2_OD + "] ";

                    //포크#2출발지 작업대[D186]
                    byTxBuff[30] = (byte)(n_START_HSPOS_FK2_OD >> 0);
                    byTxBuff[31] = (byte)(n_START_HSPOS_FK2_OD >> 8);
                    strWriteMsg += "SC_FORK2_FROM_SITE [" + n_START_HSPOS_FK2_OD + "] ";

                    //포크#2도착지 열(Bank)[D187]
                    byTxBuff[32] = (byte)(n_DEST_BANK_FK2_OD >> 0);
                    byTxBuff[33] = (byte)(n_DEST_BANK_FK2_OD >> 8);
                    strWriteMsg += "SC_FORK2_TO_BANK [" + n_DEST_BANK_FK2_OD + "] ";

                    //포크#2도착지 행(Bay)[D188]
                    byTxBuff[34] = (byte)(n_DEST_BAY_FK2_OD >> 0);
                    byTxBuff[35] = (byte)(n_DEST_BAY_FK2_OD >> 8);
                    strWriteMsg += "SC_FORK2_TO_BAY [" + n_DEST_BAY_FK2_OD + "] ";

                    //포크#2도착지 단(Level)[D189]
                    byTxBuff[36] = (byte)(n_DEST_LEVEL_FK2_OD >> 0);
                    byTxBuff[37] = (byte)(n_DEST_LEVEL_FK2_OD >> 8);
                    strWriteMsg += "SC_FORK2_TO_LEV [" + n_DEST_LEVEL_FK2_OD + "] ";

                    //포크#2도착지 작업대[D190]
                    byTxBuff[38] = (byte)(n_DEST_HSPOS_FK2_OD >> 0);
                    byTxBuff[39] = (byte)(n_DEST_HSPOS_FK2_OD >> 8);
                    strWriteMsg += "SC_FORK2_TO_SITE [" + n_DEST_HSPOS_FK2_OD + "] ";

                    //작업데이트Write Flag[D191][1로 쓰면 기상반에서 0으로 리셋] [D191]
                    byTxBuff[40] = (byte)(1 >> 0);
                    byTxBuff[41] = (byte)(1 >> 8);
                    strWriteMsg += "작업DATA WRITE [1] ";

                    //[D192]
                    byTxBuff[42] = (byte)(n_SC_PLT_JOB_TYP_OD >> 0);
                    byTxBuff[43] = (byte)(n_SC_PLT_JOB_TYP_OD >> 8);
                    strWriteMsg += "SC_PLT_JOB_TYP_OD [" + n_SC_PLT_JOB_TYP_OD + "] ";

                    //[D193]
                    byTxBuff[44] = (byte)(0 >> 0);
                    byTxBuff[45] = (byte)(0 >> 8);
                    strWriteMsg += "작업DATA WRITE [0] ";

                    //[D194]
                    byTxBuff[46] = (byte)(0 >> 0);
                    byTxBuff[47] = (byte)(0 >> 8);
                    strWriteMsg += "작업DATA WRITE [0] ";

                    //[D195]
                    byTxBuff[48] = (byte)(0 >> 0);
                    byTxBuff[49] = (byte)(0 >> 8);
                    strWriteMsg += "작업DATA WRITE [0] ";

                    //[D196]
                    byTxBuff[50] = (byte)(0 >> 0);
                    byTxBuff[51] = (byte)(0 >> 8);
                    strWriteMsg += "작업DATA WRITE [0] ";

                    //[D197]
                    byTxBuff[52] = (byte)(0 >> 0);
                    byTxBuff[53] = (byte)(0 >> 8);
                    strWriteMsg += "작업DATA WRITE [0] ";

                    //[D198]
                    byTxBuff[54] = (byte)(0 >> 0);
                    byTxBuff[55] = (byte)(0 >> 8);
                    strWriteMsg += "작업DATA WRITE [0] ";

                    //[D199]
                    byTxBuff[56] = (byte)(0 >> 0);
                    byTxBuff[57] = (byte)(0 >> 8);
                    strWriteMsg += "작업DATA WRITE [0] ";

                    //쓸 내용 및 메세지 표시.
                    MakeMsg_Imp(strTitle + strWriteMsg, m_nThNo);

                    // @.0203 기록용으로 이번 지시와 바로 앞 지시를 들고 있는다. 같은 작업을 다시 쓰는 것이면 앞 지시는 그대로 둔다. (2026-12-10)
                    {
                        if (m_strCurOrderLugg != str_LUGG_NO_FK1_OD)
                            m_strPrevOrder = m_strCurOrder;
                        m_strCurOrderLugg = str_LUGG_NO_FK1_OD;
                        m_strCurOrder = DateTime.Now.ToString("HH:mm:ss") + " 작업 " + n_LUGG_NO_FK1_OD + " 구분(D171)=" + n_JOB_TYP_OD + " 포크(D181)=" + n_USE_FK_OD
                            + " 출발(열" + n_START_BANK_FK1_OD + " 번지" + n_START_BAY_FK1_OD + " 단" + n_START_LEVEL_FK1_OD + " 작업대D176=" + n_START_HSPOS_FK1_OD + ")"
                            + " 도착(열" + n_DEST_BANK_FK1_OD + " 번지" + n_DEST_BAY_FK1_OD + " 단" + n_DEST_LEVEL_FK1_OD + " 작업대D180=" + n_DEST_HSPOS_FK1_OD + ")";
                        if (n_LUGG_NO_FK2_OD != 0)
                            m_strCurOrder += " / 포크#2 작업 " + n_LUGG_NO_FK2_OD
                                + " 출발(열" + n_START_BANK_FK2_OD + " 번지" + n_START_BAY_FK2_OD + " 단" + n_START_LEVEL_FK2_OD + " 작업대=" + n_START_HSPOS_FK2_OD + ")"
                                + " 도착(열" + n_DEST_BANK_FK2_OD + " 번지" + n_DEST_BAY_FK2_OD + " 단" + n_DEST_LEVEL_FK2_OD + " 작업대=" + n_DEST_HSPOS_FK2_OD + ")";
                    }

                    if (m_msQPlc.WRITE((byte)MelsecQ3E_UnitType.MELSECQ_CMD_WORD_UNIT,
                                                       (byte)MelsecQ3E_UnitType_DEVICE.MELSECQ_DEVICE_CODE_D,
                                                       nWriteAddr,
                                                       nWriteLen,
                                                       byTxBuff) == false)
                    {
                        if (this.m_msQPlc.IsHex)
                        {
                            MakeMsg_Error(strTitle + "SC정보변경요청 SEND [" + m_msQPlc.SndHexString + "]", m_nThNo);
                            MakeMsg_Error(strTitle + "SC정보변경요청 RECEIVE [" + m_msQPlc.RcvHexString + "]", m_nThNo);
                        }
                        if (this.m_msQPlc.IsAscii)
                        {
                            MakeMsg_Error(strTitle + "SC정보변경요청 SEND [" + m_msQPlc.SndAsciiString + "]", m_nThNo);
                            MakeMsg_Error(strTitle + "SC정보변경요청 RECEIVE [" + m_msQPlc.RcvAsciiString + "]", m_nThNo);
                        }

                        m_strLogMsg = strTitle + " SC_NO : [" + m_strScNo + "], 작업번호 : [" + str_LUGG_NO_FK1_OD + "], 작업구분 : [" + Convert.ToString("" + n_JOB_TYP_OD) + "], SC 지시 실패";
                        m_strOdTriedKey = strOdKey;     // 다시 붙은 뒤, 다시 쓰기 전에 크레인이 이미 받았는지 본다 (2026-12-08)
                        if (!InsertWcsLogPgr(m_strScNo, m_strLogMsg))
                        {
                            return false;
                        }

                        /*
                         * @.실패가 가짜 실패인지 확인한다. (2026-12-08, 기존 ECS RetrieveRoutine / StoreRoutine 의 else 쪽)
                         *   곧바로 다시 쓰면 위험하다. 3초 뒤 크레인 상태를 읽어 크레인 작업번호가 지시한 번호면
                         *   "전송 실패 하였으나 설비가 구동하므로" 받은 것으로 처리한다. 아래 성공 처리로 이어 간다.
                         *   읽지 못했거나 번호가 다르면 전처럼 통신을 끊고 다시 붙는다.
                         */
                        bool bFake = false;
                        if (m_bOdConfirm && (n_LUGG_NO_FK1_OD != 0 || n_LUGG_NO_FK2_OD != 0))
                        {
                            Thread.Sleep(m_nOdRecheckMs);
                            if (ScReadStatus() && OdTaken(n_USE_FK_OD, n_LUGG_NO_FK1_OD, n_LUGG_NO_FK2_OD))
                                bFake = true;
                        }
                        if (!bFake)
                            return false;

                        m_strLogMsg = strTitle + " SC_NO : [" + m_strScNo + "], 작업번호 : [" + str_LUGG_NO_FK1_OD + "], 전송은 실패했으나 크레인이 지시를 받았다. " + OdRdText();
                        MakeMsg_Imp(m_strLogMsg, m_nThNo);
                        InsertWcsLogPgr(m_strScNo, m_strLogMsg);
                    }
                    if (this.m_msQPlc.IsHex)
                    {
                        MakeMsg_Imp(strTitle + "SC정보변경요청 SEND [" + m_msQPlc.SndHexString + "]", m_nThNo);
                        MakeMsg_Imp(strTitle + "SC정보변경요청 RECEIVE [" + m_msQPlc.RcvHexString + "]", m_nThNo);
                    }
                    if (this.m_msQPlc.IsAscii)
                    {
                        MakeMsg_Imp(strTitle + "SC정보변경요청 SEND [" + m_msQPlc.SndAsciiString + "]", m_nThNo);
                        MakeMsg_Imp(strTitle + "SC정보변경요청 RECEIVE [" + m_msQPlc.RcvAsciiString + "]", m_nThNo);
                    }

                    // @.PLC 에 썼다. 여기서부터는 실패해도 같은 지시를 다시 쓰지 않는다. 로그 저장 실패로는 멈추지 않는다. (2026-11-23)
                    m_strOdSentKey = strOdKey;
                    m_strOdTriedKey = "";
                    m_nOdSentResult = 0;

                    /*
                     * @.크레인이 지시를 받았는지 확인한다. (2026-12-08, 위 m_bOdConfirm 설명)
                     *   작업번호가 없는 지시(홈복귀)는 번호로 가릴 수 없어 확인하지 않는다.
                     *   읽기가 실패하면(통신 끊김) 그대로 돌아간다. m_strOdSentKey 가 남아 있어 다시 붙은 뒤 위에서 마저 가린다.
                     */
                    if (m_bOdConfirm && (n_LUGG_NO_FK1_OD != 0 || n_LUGG_NO_FK2_OD != 0))
                    {
                        /*
                         * 1) OD_CONFIRM_MS(2초) 동안 받기를 기다린다. (기존 ECS : 쓰기 성공 뒤 2초, 작업번호 확인)
                         * 2) 그래도 받지 않았으면 실패로 보되, 곧바로 다시 지시하지 않는다. OD_RECHECK_MS(3초) 뒤 크레인 상태를 다시 읽어
                         *    크레인 작업번호가 지시한 번호면 받은 것으로 처리한다. (기존 ECS : 실패가 가짜 실패인지 확인한다)
                         *    그때도 아니면 받지 않은 것이다.
                         * 기다리는 동안에도 크레인 상태를 0.2초마다 읽어 DB 에 적고, Client 의 명령(비상정지, 정지, 에러 해제 등)을 처리한다.
                         */
                        int nCfT0 = Environment.TickCount;
                        bool bTaken = false;
                        bool bRecheck = false;
                        while (true)
                        {
                            Thread.Sleep(200);
                            if (!ScReadStatus()) return false;
                            if (OdTaken(n_USE_FK_OD, n_LUGG_NO_FK1_OD, n_LUGG_NO_FK2_OD)) { bTaken = true; break; }
                            int nCfMs = unchecked(Environment.TickCount - nCfT0);
                            if (!bRecheck && nCfMs >= m_nOdConfirmMs)
                            {
                                bRecheck = true;
                                MakeMsg_Imp(strTitle + " SC_NO : [" + m_strScNo + "], 작업번호 : [" + str_LUGG_NO_FK1_OD + "], 크레인이 아직 지시를 받지 않았다. "
                                          + (m_nOdRecheckMs / 1000.0).ToString("0.#") + "초 뒤 다시 확인한다. " + OdRdText(), m_nThNo);
                            }
                            if (nCfMs >= m_nOdConfirmMs + m_nOdRecheckMs) break;
                            if (!SC_CMD_RQ_YN()) return false;
                            // 수동 절단이면 여기서 가리지 않는다. m_strOdSentKey 가 남아 있어 다시 붙은 뒤 위에서 그때 읽은 값으로 가린다.
                            if (m_bManualStop) return false;
                        }

                        if (!bTaken)
                        {
                            m_nOdSentResult = 2;
                            m_nOdFailCount++;
                            m_strLogMsg = strTitle + " SC_NO : [" + m_strScNo + "], 작업번호 : [" + str_LUGG_NO_FK1_OD + "], 작업구분 : [" + Convert.ToString("" + n_JOB_TYP_OD)
                                        + "], SC 지시 수령 대기 - 크레인이 지시를 받지 않았다. 계속 지켜본다. " + OdRdText() + " (연속 " + m_nOdFailCount + "번째) 보낸 값 : " + strWriteMsg;
                            MakeMsg_Error(m_strLogMsg, m_nThNo);
                            InsertWcsLogPgr(m_strScNo, m_strLogMsg);

                            // 기존 ECS : 잇달아 지시가 먹지 않으면 비상정지를 걸어 사람을 부른다.
                            if (m_bOdFailEstop && m_nOdFailCount >= m_nOdFailEstopCnt)
                            {
                                m_nOdFailCount = 0;
                                bool bEs = UpdateSC_CMD_EMERGENCY();
                                m_strLogMsg = strTitle + " SC_NO : [" + m_strScNo + "], 작업지시 오류가 " + m_nOdFailEstopCnt + "번 이어져 비상정지를 낸다. [요청=" + (bEs ? "정상" : "실패") + "]";
                                MakeMsg_Error(m_strLogMsg, m_nThNo);
                                InsertWcsLogPgr(m_strScNo, m_strLogMsg);
                            }

                            if (!UpdateSC_OD_REJECT())
                            {
                                return false;       // m_strOdSentKey / m_nOdSentResult 가 남아 있어 다음 바퀴에는 DB 표시만 다시 한다
                            }
                            m_strOdSentKey = "";
                            m_nOdSentResult = 0;
                            return true;
                        }
                    }
                    m_nOdSentResult = 1;
                    m_nOdFailCount = 0;

                    //성공 로그 남기기
                    m_strLogMsg = strTitle + " SC_NO : [" + m_strScNo + "], 작업번호 : [" + str_LUGG_NO_FK1_OD + "], 작업구분 : [" + Convert.ToString("" + n_JOB_TYP_OD) + "], SC 지시 성공";
                    InsertWcsLogPgr(m_strScNo, m_strLogMsg);

                    /*
                     * OD_RQ_YN = 'N' 업데이트 + 크레인이 지금 들고 있는 작업번호 기록
                     *
                     *   ITN_LUGG_FK1/FK2 는 "이 크레인이 지금 어느 작업을 들고 있나" 다.
                     *   IO_SCH 의 완료 조회(SC_COMP_CHK)가 이 값으로 작업을 찾는다.
                     *
                     *   전에는 포크#2 자리에 "0" 을 박아 넣었다. 그래서
                     *     - 트윈 지시에서 포크#2 작업을 못 찾아 짝이 안 닫혔고
                     *     - 포크#2 단독 지시는 FK1 이 0 이라 아예 찾지 못해
                     *       그 작업이 구동중(21)에 영원히 멈췄다.
                     *   실제로 쓴 값을 그대로 적는다.
                     */
                    if (!UpdateSC_OD_RQ_YN(str_LUGG_NO_FK1_OD, str_LUGG_NO_FK2_OD))
                    {
                        return false;       // m_strOdSentKey 가 남아 있어 다음 바퀴에는 DB 표시만 다시 한다
                    }
                    m_strOdSentKey = "";
                    m_nOdSentResult = 0;
                }

                return true;
            }
            catch (Exception ex)
            {
                string msg = strTitle + " " + ex.Message;
                SetErrorMsg("Comm" + m_nThNo + ex.Message);
                MakeMsg_Error(ex.Message, m_nThNo);
                InsertWcsLogPgr(m_strScNo, msg);
                return false;
            }
        }
        #endregion

        #region [UpdateSC_DATA] :: SC_DATA 업데이트 함수
        public bool UpdateSC_DATA(string  strONLINE_MODE_RD       
                                  ,string strAUTO_MODE_RD      
                                  ,string strSENSOR_FK_RD      
                                  ,string strUCSTATUS_RD       
                                  ,string strPOS_H_RD          
                                  ,string strPOS_V_RD          
                                  ,string strFORKPOS_FK1_RD    
                                  ,string strFORKPOS_FK2_RD    
                                  ,string strERR_CODE_RD       
                                  ,string strERR_STA_FK1_RD    
                                  ,string strERR_STA_FK2_RD    
                                  ,string strACTIVE_MODE_RD    
                                  ,string strCOMPLETE_RD       
                                  ,string strJOB_TYP_RD        
                                  ,string strLUGG_NO_FK1_RD    
                                  ,string strSTART_BANK_FK1_RD 
                                  ,string strSTART_HSPOS_FK1_RD
                                  ,string strDEST_BANK_FK1_RD  
                                  ,string strDEST_HSPOS_FK1_RD 
                                  ,string strUSE_FK_RD         
                                  ,string strLUGG_NO_FK2_RD    
                                  ,string strSTART_BANK_FK2_RD 
                                  ,string strSTART_HSPOS_FK2_RD
                                  ,string strDEST_BANK_FK2_RD  
                                  ,string strDEST_HSPOS_FK2_RD 
                                  ,string strSTART_BAY_FK1_RD  
                                  ,string strSTART_LEVEL_FK1_RD
                                  ,string strSTART_BAY_FK2_RD  
                                  ,string strSTART_LEVEL_FK2_RD
                                  ,string strDEST_BAY_FK1_RD   
                                  ,string strDEST_LEVEL_FK1_RD 
                                  ,string strDEST_BAY_FK2_RD   
                                  ,string strDEST_LEVEL_FK2_RD
                                  , string strSC_PLT_JOB_TYP_RD)
		{
            string strTitle = "[UpdateSC_DATA] ";

            try
            {
                m_msQPlc._pBdb.BeginTrans();

                strSql = "";
                strSql += CRLF + " UPDATE SC_DATA                                           ";
                strSql += CRLF + "    SET ONLINE_MODE_RD           = :ONLINE_MODE_RD        ";
                strSql += CRLF + "        ,AUTO_MODE_RD            = :AUTO_MODE_RD          ";
                strSql += CRLF + "        ,SENSOR_FK_RD            = :SENSOR_FK_RD          ";
                strSql += CRLF + "        ,UCSTATUS_RD             = :UCSTATUS_RD           ";
                strSql += CRLF + "        ,POS_H_RD                = :POS_H_RD              ";
                strSql += CRLF + "        ,POS_V_RD                = :POS_V_RD              ";
                strSql += CRLF + "        ,FORKPOS_FK1_RD          = :FORKPOS_FK1_RD        ";
                strSql += CRLF + "        ,FORKPOS_FK2_RD          = :FORKPOS_FK2_RD        ";
                strSql += CRLF + "        ,ERR_CODE_RD             = :ERR_CODE_RD           ";
                strSql += CRLF + "        ,ERR_STA_FK1_RD          = :ERR_STA_FK1_RD        ";
                strSql += CRLF + "        ,ERR_STA_FK2_RD          = :ERR_STA_FK2_RD        ";
                strSql += CRLF + "        ,ACTIVE_MODE_RD          = :ACTIVE_MODE_RD        ";
                strSql += CRLF + "        ,COMPLETE_RD             = :COMPLETE_RD           ";
                strSql += CRLF + "        ,JOB_TYP_RD              = :JOB_TYP_RD            ";
                strSql += CRLF + "        ,LUGG_NO_FK1_RD          = :LUGG_NO_FK1_RD        ";
                strSql += CRLF + "        ,START_BANK_FK1_RD       = :START_BANK_FK1_RD     ";
                strSql += CRLF + "        ,START_HSPOS_FK1_RD      = :START_HSPOS_FK1_RD    ";
                strSql += CRLF + "        ,DEST_BANK_FK1_RD        = :DEST_BANK_FK1_RD      ";
                strSql += CRLF + "        ,DEST_HSPOS_FK1_RD       = :DEST_HSPOS_FK1_RD     ";
                strSql += CRLF + "        ,USE_FK_RD               = :USE_FK_RD             ";
                strSql += CRLF + "        ,LUGG_NO_FK2_RD          = :LUGG_NO_FK2_RD        ";
                strSql += CRLF + "        ,START_BANK_FK2_RD       = :START_BANK_FK2_RD     ";
                strSql += CRLF + "        ,START_HSPOS_FK2_RD      = :START_HSPOS_FK2_RD    ";
                strSql += CRLF + "        ,DEST_BANK_FK2_RD        = :DEST_BANK_FK2_RD      ";
                strSql += CRLF + "        ,DEST_HSPOS_FK2_RD       = :DEST_HSPOS_FK2_RD     ";
                strSql += CRLF + "        ,START_BAY_FK1_RD        = :START_BAY_FK1_RD      ";
                strSql += CRLF + "        ,START_LEVEL_FK1_RD      = :START_LEVEL_FK1_RD    ";
                strSql += CRLF + "        ,START_BAY_FK2_RD        = :START_BAY_FK2_RD      ";
                strSql += CRLF + "        ,START_LEVEL_FK2_RD      = :START_LEVEL_FK2_RD    ";
                strSql += CRLF + "        ,DEST_BAY_FK1_RD         = :DEST_BAY_FK1_RD       ";
                strSql += CRLF + "        ,DEST_LEVEL_FK1_RD       = :DEST_LEVEL_FK1_RD     ";
                strSql += CRLF + "        ,DEST_BAY_FK2_RD         = :DEST_BAY_FK2_RD       ";
                strSql += CRLF + "        ,DEST_LEVEL_FK2_RD       = :DEST_LEVEL_FK2_RD     ";
                strSql += CRLF + "        ,SC_PLT_JOB_TYP_RD       = :SC_PLT_JOB_TYP_RD     ";
                strSql += CRLF + "        ,READ_UPD_DT             = " + DbLang.SYSDATE + " ";
                // @.'F'(수령 대기)와 'A'(받았다. IO_SCH 가 작업을 21 로 올리기 전)는 여기서 지우지 않는다. (2026-12-10)
                //   'F' 는 ScPendingOrderCheck / DELFK 가, 'A' 는 IO_SCH 의 ScOrderAcceptCheck 가 지운다.
                strSql += CRLF + "        ,OD_RQ_FLAG              = CASE WHEN OD_RQ_FLAG IN ('F', 'A') THEN OD_RQ_FLAG ELSE 'N' END ";
                if (m_blHostSendYN == true)
                {
                    strSql += CRLF + "        ,HOST_SEND_YN             = 'N'               ";
                }
                if (m_blHostErrSendYN == true)
                {
                    strSql += CRLF + "        ,HOST_ERR_SEND_YN         = 'N'               ";
                }
                strSql += CRLF + " WHERE WH_TYP = :WH_TYP                                   ";
                strSql += CRLF + "   AND PLC_NO = :PLC_NO                                   ";
                strSql += CRLF + "   AND SC_NO  = :SC_NO                                    ";

                m_msQPlc._pBdb.mComMain.CommandType = CommandType.Text;
                m_msQPlc._pBdb.mComMain.Parameters.Clear();
                m_msQPlc._pBdb.mComMain.Parameters.Add("ONLINE_MODE_RD", DbLang.VARCHAR, 255).Value = strONLINE_MODE_RD;
                m_msQPlc._pBdb.mComMain.Parameters.Add("AUTO_MODE_RD", DbLang.VARCHAR, 255).Value = strAUTO_MODE_RD;
                m_msQPlc._pBdb.mComMain.Parameters.Add("SENSOR_FK_RD", DbLang.VARCHAR, 255).Value = strSENSOR_FK_RD;
                m_msQPlc._pBdb.mComMain.Parameters.Add("UCSTATUS_RD", DbLang.VARCHAR, 255).Value = strUCSTATUS_RD;
                m_msQPlc._pBdb.mComMain.Parameters.Add("POS_H_RD", DbLang.VARCHAR, 255).Value = strPOS_H_RD;
                m_msQPlc._pBdb.mComMain.Parameters.Add("POS_V_RD", DbLang.VARCHAR, 255).Value = strPOS_V_RD;
                m_msQPlc._pBdb.mComMain.Parameters.Add("FORKPOS_FK1_RD", DbLang.VARCHAR, 255).Value = strFORKPOS_FK1_RD;
                m_msQPlc._pBdb.mComMain.Parameters.Add("FORKPOS_FK2_RD", DbLang.VARCHAR, 255).Value = strFORKPOS_FK2_RD;
                m_msQPlc._pBdb.mComMain.Parameters.Add("ERR_CODE_RD", DbLang.VARCHAR, 255).Value = strERR_CODE_RD;
                m_msQPlc._pBdb.mComMain.Parameters.Add("ERR_STA_FK1_RD", DbLang.VARCHAR, 255).Value = strERR_STA_FK1_RD;
                m_msQPlc._pBdb.mComMain.Parameters.Add("ERR_STA_FK2_RD", DbLang.VARCHAR, 255).Value = strERR_STA_FK2_RD;
                m_msQPlc._pBdb.mComMain.Parameters.Add("ACTIVE_MODE_RD", DbLang.VARCHAR, 255).Value = strACTIVE_MODE_RD;
                m_msQPlc._pBdb.mComMain.Parameters.Add("COMPLETE_RD", DbLang.VARCHAR, 255).Value = strCOMPLETE_RD;
                m_msQPlc._pBdb.mComMain.Parameters.Add("JOB_TYP_RD", DbLang.VARCHAR, 255).Value = strJOB_TYP_RD;
                m_msQPlc._pBdb.mComMain.Parameters.Add("LUGG_NO_FK1_RD", DbLang.VARCHAR, 255).Value = strLUGG_NO_FK1_RD;
                m_msQPlc._pBdb.mComMain.Parameters.Add("START_BANK_FK1_RD", DbLang.VARCHAR, 255).Value = strSTART_BANK_FK1_RD;
                m_msQPlc._pBdb.mComMain.Parameters.Add("START_HSPOS_FK1_RD", DbLang.VARCHAR, 255).Value = strSTART_HSPOS_FK1_RD;
                m_msQPlc._pBdb.mComMain.Parameters.Add("DEST_BANK_FK1_RD", DbLang.VARCHAR, 255).Value = strDEST_BANK_FK1_RD;
                m_msQPlc._pBdb.mComMain.Parameters.Add("DEST_HSPOS_FK1_RD", DbLang.VARCHAR, 255).Value = strDEST_HSPOS_FK1_RD;
                m_msQPlc._pBdb.mComMain.Parameters.Add("USE_FK_RD", DbLang.VARCHAR, 255).Value = strUSE_FK_RD;
                m_msQPlc._pBdb.mComMain.Parameters.Add("LUGG_NO_FK2_RD", DbLang.VARCHAR, 255).Value = strLUGG_NO_FK2_RD;
                m_msQPlc._pBdb.mComMain.Parameters.Add("START_BANK_FK2_RD", DbLang.VARCHAR, 255).Value = strSTART_BANK_FK2_RD;
                m_msQPlc._pBdb.mComMain.Parameters.Add("START_HSPOS_FK2_RD", DbLang.VARCHAR, 255).Value = strSTART_HSPOS_FK2_RD;
                m_msQPlc._pBdb.mComMain.Parameters.Add("DEST_BANK_FK2_RD", DbLang.VARCHAR, 255).Value = strDEST_BANK_FK2_RD;
                m_msQPlc._pBdb.mComMain.Parameters.Add("DEST_HSPOS_FK2_RD", DbLang.VARCHAR, 255).Value = strDEST_HSPOS_FK2_RD;
                m_msQPlc._pBdb.mComMain.Parameters.Add("START_BAY_FK1_RD", DbLang.VARCHAR, 255).Value = strSTART_BAY_FK1_RD;
                m_msQPlc._pBdb.mComMain.Parameters.Add("START_LEVEL_FK1_RD", DbLang.VARCHAR, 255).Value = strSTART_LEVEL_FK1_RD;
                m_msQPlc._pBdb.mComMain.Parameters.Add("START_BAY_FK2_RD", DbLang.VARCHAR, 255).Value = strSTART_BAY_FK2_RD;
                m_msQPlc._pBdb.mComMain.Parameters.Add("START_LEVEL_FK2_RD", DbLang.VARCHAR, 255).Value = strSTART_LEVEL_FK2_RD;
                m_msQPlc._pBdb.mComMain.Parameters.Add("DEST_BAY_FK1_RD", DbLang.VARCHAR, 255).Value = strDEST_BAY_FK1_RD;
                m_msQPlc._pBdb.mComMain.Parameters.Add("DEST_LEVEL_FK1_RD", DbLang.VARCHAR, 255).Value = strDEST_LEVEL_FK1_RD;
                m_msQPlc._pBdb.mComMain.Parameters.Add("DEST_BAY_FK2_RD", DbLang.VARCHAR, 255).Value = strDEST_BAY_FK2_RD;
                m_msQPlc._pBdb.mComMain.Parameters.Add("DEST_LEVEL_FK2_RD", DbLang.VARCHAR, 255).Value = strDEST_LEVEL_FK2_RD;
                m_msQPlc._pBdb.mComMain.Parameters.Add("SC_PLT_JOB_TYP_RD", DbLang.VARCHAR, 255).Value = strSC_PLT_JOB_TYP_RD;
                m_msQPlc._pBdb.mComMain.Parameters.Add("WH_TYP", DbLang.VARCHAR, 255).Value = m_strWh_typ;
                m_msQPlc._pBdb.mComMain.Parameters.Add("PLC_NO", DbLang.VARCHAR, 255).Value = m_strPlc_No;
                m_msQPlc._pBdb.mComMain.Parameters.Add("SC_NO", DbLang.VARCHAR, 255).Value = m_strScNo;

                ReqCnt = m_msQPlc._pBdb.ExcuteNonQry(strSql);

                if (ReqCnt < 0)
                {
                    m_msQPlc._pBdb.Rollback();
                    SetErrorMsg("Comm" + m_nThNo + " :" + strTitle + "SC정보 변경 중 에러(SC_DATA)., MSG [" + m_msQPlc._pBdb.ErrMsg + "]");
                    MakeMsg_Error(strTitle + "SC정보 변경 중 에러(SC_DATA)., MSG [" + m_msQPlc._pBdb.ErrMsg + "]", m_nThNo);
                    return false;
                }

                if (ReqCnt == 0)
                {
                    m_msQPlc._pBdb.Rollback();
                    SetErrorMsg("Comm" + m_nThNo + " :" + strTitle + "SC정보 변경 중 DATA가 없습니다., PLC_NO [" + m_strPlc_No + "] " + "SC_NO [" + m_strScNo + "]");
                    MakeMsg_Error(strTitle + "SC정보 변경 중 DATA가 없습니다., SC_NO [" + m_strScNo.ToString() + "]", m_nThNo);
                    return false;
                }

                m_msQPlc._pBdb.Commit();
                return true;
            }
            catch (Exception ex)
            {
                m_msQPlc._pBdb.Rollback();
                SetErrorMsg("Comm" + m_nThNo + " :" + strTitle + "SC정보 변경 중 에러(SC_DATA)., EXCEPTION MSG [" + ex.ToString() + "]");
                MakeMsg_Error(strTitle + "SC정보 변경 중 에러(SC_DATA)., EXCEPTION MSG [" + ex.ToString() + "]", m_nThNo);
                return false;
            }
		}
        #endregion

        #region [InsertWcsLogPgr] :: WCS_LOG_PGR에 LOG 남기기
        // @.로그 문장에서 작업번호를 뽑는다. ("작업번호 : [8137]" / "작업번호:[8137]" / "JOB[8137]"). 없으면 null -> WCS 로그 조회의 작업번호 칸이 채워진다.
        private static string PsLuggNoOfLog(string strMsg)
        {
            if (string.IsNullOrEmpty(strMsg)) return null;
            System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(strMsg, @"(?:작업번호\s*:?\s*\[|JOB\[)\s*(\d+)\s*\]");
            return m.Success ? m.Groups[1].Value : null;
        }

        public bool InsertWcsLogPgr(string strTRACK_NO, string strLOG_MSG)
        {
            try
            {
                m_msQPlc._pBdb.BeginTrans();

                strSql = "";
                strSql += CRLF + "INSERT INTO WCS_LOG_PGR (WH_TYP                ";
                strSql += CRLF + "						  ,INS_DT                ";
                strSql += CRLF + "						  ,LOG_SEQ               ";
                strSql += CRLF + "						  ,LUGG_NO               ";
                strSql += CRLF + "						  ,BCR_BOTTOM            ";
                strSql += CRLF + "						  ,BCR_TOP               ";
                strSql += CRLF + "						  ,PGR_NM                ";
                strSql += CRLF + "						  ,LOG_KOR               ";
                strSql += CRLF + "						  ,TRACK_FROM            ";
                strSql += CRLF + "						  ,TRACK_TO              ";
                strSql += CRLF + "						  ,JOB_STA               ";
                strSql += CRLF + "						  ,RQ_INS_ID             ";
                strSql += CRLF + "						  ,RQ_INS_DT             ";
                strSql += CRLF + "						  ,EQP_TYP )             ";
                strSql += CRLF + "				VALUES    (:WH_TYP               ";
                strSql += CRLF + "						  ," + DbLang.SYSDATE + "";
                strSql += CRLF + "						  ,NEXTVAL('LOG_SEQ')    ";
                strSql += CRLF + "						  ,:LUGG_NO              ";
                strSql += CRLF + "						  ,NULL                  ";
                strSql += CRLF + "						  ,NULL                  ";
                strSql += CRLF + "						  ,:PGR_NM               ";
                strSql += CRLF + "						  ,:LOG_KOR              ";
                strSql += CRLF + "						  ,NULL                  ";
                strSql += CRLF + "						  ,NULL                  ";
                strSql += CRLF + "						  ,:JOB_STA              ";
                strSql += CRLF + "						  ,:RQ_INS_ID            ";
                strSql += CRLF + "						  ," + DbLang.SYSDATE + "";
                strSql += CRLF + "						  ,:EQP_TYP )            ";


                m_msQPlc._pBdb.mComMain.CommandType = CommandType.Text;
                m_msQPlc._pBdb.mComMain.Parameters.Clear();

                m_msQPlc._pBdb.mComMain.Parameters.Add("WH_TYP", DbLang.VARCHAR, 255).Value = m_strWh_typ;
                m_msQPlc._pBdb.mComMain.Parameters.Add("LUGG_NO", DbLang.VARCHAR, 255).Value = (object)PsLuggNoOfLog(strLOG_MSG) ?? DBNull.Value;
                m_msQPlc._pBdb.mComMain.Parameters.Add("PGR_NM", DbLang.VARCHAR, 255).Value = m_strLogFileNm;
                m_msQPlc._pBdb.mComMain.Parameters.Add("LOG_KOR", DbLang.VARCHAR, 255).Value = strLOG_MSG;
                m_msQPlc._pBdb.mComMain.Parameters.Add("JOB_STA", DbLang.VARCHAR, 255).Value = "999";
                m_msQPlc._pBdb.mComMain.Parameters.Add("RQ_INS_ID", DbLang.VARCHAR, 255).Value = strTRACK_NO;
                m_msQPlc._pBdb.mComMain.Parameters.Add("EQP_TYP", DbLang.VARCHAR, 255).Value = m_strEqmtTyp;
                nSelCnt = m_msQPlc._pBdb.ExcuteNonQry(strSql);

                if (nSelCnt < 0)
                {
                    m_msQPlc._pBdb.Rollback();
                    SetErrorMsg("Comm" + m_nThNo + " :[InsertWcsLogPgr] 쓰기지시 후 상태값 변경중 ERROR., PLC_NO [" + m_strPlc_No + "] TRACK_NO [" + strTRACK_NO + "] MSG [" + m_msQPlc._pBdb.ErrMsg + "]");
                    MakeMsg_Error("[InsertWcsLogPgr] 쓰기지시 후 상태값 변경중 ERROR., PLC_NO [" + m_strPlc_No + "] TRACK_NO [" + strTRACK_NO + "] MSG [" + m_msQPlc._pBdb.ErrMsg + "]", m_nThNo);
                    return false;
                }

                if (nSelCnt == 0)
                {
                    m_msQPlc._pBdb.Rollback();
                    SetErrorMsg("Comm" + m_nThNo + " :[InsertWcsLogPgr]쓰기지시 후 상태값 변경중 DATA가 없습니다., PLC_NO [" + m_strPlc_No + "] TRACK_NO [" + strTRACK_NO + "]");
                    MakeMsg_Error("[InsertWcsLogPgr] 쓰기지시 후 상태값 변경중 DATA가 없습니다.,PLC_NO [" + m_strPlc_No + "]  TRACK_NO [" + strTRACK_NO + "]", m_nThNo);
                    return false;

                }

                m_msQPlc._pBdb.Commit();
                return true;

            }
            catch (Exception ex)
            {
                m_msQPlc._pBdb.Rollback();
                SetErrorMsg("Comm" + m_nThNo + " :[InsertWcsLogPgr] 쓰기지시 후 상태값 변경중 ERROR., PLC_NO [" + m_strPlc_No + "] TRACK_NO  [" + strTRACK_NO + "] MSG [" + ex.ToString() + "]");
                MakeMsg_Error("[InsertWcsLogPgr] 쓰기지시 후 상태값 변경중 ERROR., PLC_NO [" + strTRACK_NO + "] MSG [" + ex.ToString() + "]", m_nThNo);
                return false;
            }
        }
        #endregion

        #region [ResolveWhTypFromDb] :: 창고구분을 SC_DATA 에서 되찾는다
        /*
         * ResolveWhTypFromDb :: 이 호기(SC_NO)의 WH_TYP 를 SC_DATA 에서 읽어 m_strWh_typ 에 맞춘다.
         *
         *   INI 는 거들 뿐이다. 설비가 어느 창고 것인지는 SC_DATA.WH_TYP 가 정한다.
         *   못 읽으면(행이 없거나 DB 오류) INI 값을 그대로 둔다.
         */
        private void ResolveWhTypFromDb()
        {
            string strTitle = "[ResolveWhTypFromDb]";
            try
            {
                string CRLF = "\r\n";
                string strSql = "";
                strSql += CRLF + "SELECT WH_TYP           ";
                strSql += CRLF + "  FROM SC_DATA          ";
                strSql += CRLF + " WHERE SC_NO  = :SC_NO  ";
                strSql += CRLF + "   AND PLC_NO = :PLC_NO ";

                m_msQPlc._pBdb.mComMain.CommandType = CommandType.Text;
                m_msQPlc._pBdb.mComMain.Parameters.Clear();
                m_msQPlc._pBdb.mComMain.Parameters.Add("SC_NO",  DbLang.VARCHAR, 255).Value = m_strScNo;
                m_msQPlc._pBdb.mComMain.Parameters.Add("PLC_NO", DbLang.VARCHAR, 255).Value = m_strPlc_No;
                int nSelCnt = m_msQPlc._pBdb.ExcuteQry(strSql);
                if (nSelCnt <= 0)
                {
                    MakeMsg_Error(strTitle + "SC_DATA 에 이 호기가 없습니다. INI 창고구분 [" + m_strWh_typ + "] 그대로 씁니다. SC_NO [" + m_strScNo + "] PLC_NO [" + m_strPlc_No + "]", m_nThNo);
                    return;
                }

                string strDbWh = ("" + m_msQPlc._pBdb.mDtMain.Rows[0]["WH_TYP"]).Trim();
                if (strDbWh == "" || strDbWh == m_strWh_typ) return;

                MakeMsg_Imp(strTitle + "창고구분을 INI [" + m_strWh_typ + "] 에서 SC_DATA [" + strDbWh + "] 로 맞춥니다. SC_NO [" + m_strScNo + "]", m_nThNo);
                m_strWh_typ = strDbWh;
            }
            catch (Exception ex)
            {
                MakeMsg_Error(strTitle + "Exception Error " + ex.Message, m_nThNo);
            }
        }
        #endregion

        #region [Communication] :: EQP_MST의 CONNECT 여부 설정
        public bool Communication(string CONNECTED_YN, string WH_TYP, string EQP_TYP, string PLC_NO)
        {
            string strTitle = "[Communication]";

            try
            {
                m_msQPlc._pBdb.BeginTrans();

                string strSql = "";
                string CRLF = "\r\n";
                int nSelCnt;

                MakeMsg("PLC 통신 OK", m_nThNo);

                strSql = "";
                strSql += CRLF + "UPDATE EQP_MST                                    ";
                strSql += CRLF + "   SET CONNECTED_YN      = :CONNECTED_YN          ";
                strSql += CRLF + "      ,UPD_DT            = " + DbLang.SYSDATE + " ";
                strSql += CRLF + "      ,PLC_PORT          = :PLC_PORT              ";
                strSql += CRLF + "WHERE  WH_TYP            = :WH_TYP                ";
                strSql += CRLF + "AND    EQP_TYP           = :EQP_TYP               ";
                strSql += CRLF + "AND    PLC_NO            = :PLC_NO                ";

                m_msQPlc._pBdb.mComMain.CommandType = CommandType.Text;
                m_msQPlc._pBdb.mComMain.Parameters.Clear();
                m_msQPlc._pBdb.mComMain.Parameters.Add("CONNECTED_YN", DbLang.VARCHAR).Value = CONNECTED_YN;
                m_msQPlc._pBdb.mComMain.Parameters.Add("PLC_PORT", DbLang.VARCHAR, 255).Value = Convert.ToString("" + m_nCurPort);
                m_msQPlc._pBdb.mComMain.Parameters.Add("WH_TYP", DbLang.VARCHAR, 255).Value = WH_TYP;
                m_msQPlc._pBdb.mComMain.Parameters.Add("EQP_TYP", DbLang.VARCHAR, 255).Value = EQP_TYP;
                m_msQPlc._pBdb.mComMain.Parameters.Add("PLC_NO", DbLang.VARCHAR, 255).Value = PLC_NO;
                nSelCnt = m_msQPlc._pBdb.ExcuteNonQry(strSql);
                if (nSelCnt < 0)
                {
                    m_msQPlc._pBdb.Rollback();
                    MakeMsg_Error(strTitle + "PLC정보 변경중 ERROR. ErrorMsg [" + m_msQPlc._pBdb.ErrMsg + "] WH_TYP [" + WH_TYP + "] EQP_TYP [" + EQP_TYP + "]  PLC_NO [" + PLC_NO + "]", m_nThNo);
                    return false;
                }

                if (nSelCnt == 0)
                {
                    m_msQPlc._pBdb.Rollback();
                    MakeMsg_Error(strTitle + "PLC정보 변경중 Data가 없습니다.WH_TYP [" + WH_TYP + "] EQP_TYP [" + EQP_TYP + "] PLC_NO [" + PLC_NO + "] CONNECTED_YN [" + CONNECTED_YN + "]", m_nThNo);
                    return false;
                }

                m_msQPlc._pBdb.Commit();
                return true;
            }
            catch (Exception ex)
            {
                m_msQPlc._pBdb.Rollback();
                MakeMsg_Error(strTitle + "Exception Error" + ex.Message, m_nThNo);
                return false;
            }
        }
        #endregion

        #region [InsertEQMT_ERR_LOG] :: SC 에러상태면 이력에 남기기
        public bool InsertEQMT_ERR_LOG(string pWH_TYP,
                                       string pEQP_TYP,
                                       string pEQP_NO,
                                       string pEQP_ERR_CD,
                                       string pLUGG_NO)
        {
            try
            {
                m_msQPlc._pBdb.BeginTrans();

                strSql = "";
                strSql += CRLF + "INSERT INTO EQP_ERR_HIS (WH_TYP                 ";
                strSql += CRLF + "                       , EQP_TYP                ";
                strSql += CRLF + "                       , EQP_NO                 ";
                strSql += CRLF + "                       , ERROR_DT               ";
                strSql += CRLF + "                       , EQP_ERR_CD             ";
                strSql += CRLF + "                       , BCR_BOTTOM             ";
                strSql += CRLF + "                       , BCR_TOP                ";
                strSql += CRLF + "                       , LUGG_NO)               ";
                strSql += CRLF + "                VALUES  (:WH_TYP                ";
                strSql += CRLF + "                       , :EQP_TYP               ";
                strSql += CRLF + "                       , :EQP_NO                ";
                strSql += CRLF + "                       , " + DbLang.SYSDATE + " ";
                strSql += CRLF + "                       , :EQP_ERR_CD            ";
                strSql += CRLF + "                       , null                   ";
                strSql += CRLF + "                       , null                   ";
                strSql += CRLF + "                       , :LUGG_NO)              ";



                m_msQPlc._pBdb.mComMain.CommandType = CommandType.Text;
                m_msQPlc._pBdb.mComMain.Parameters.Clear();
                m_msQPlc._pBdb.mComMain.Parameters.Add("WH_TYP", DbLang.VARCHAR, 255).Value = pWH_TYP;
                m_msQPlc._pBdb.mComMain.Parameters.Add("EQP_TYP", DbLang.VARCHAR, 255).Value = pEQP_TYP;
                m_msQPlc._pBdb.mComMain.Parameters.Add("EQP_NO", DbLang.VARCHAR, 255).Value = pEQP_NO;
                m_msQPlc._pBdb.mComMain.Parameters.Add("EQP_ERR_CD", DbLang.VARCHAR, 255).Value = pEQP_ERR_CD;
                m_msQPlc._pBdb.mComMain.Parameters.Add("LUGG_NO", DbLang.VARCHAR, 255).Value = pLUGG_NO;
                nSelCnt = m_msQPlc._pBdb.ExcuteNonQry(strSql);

                if (nSelCnt < 0)
                {
                    m_msQPlc._pBdb.Rollback();
                    MakeMsg_Error("[InsertEQMT_ERR_LOG]:: Error:PLC설비 에러 로깅 실패 ", m_nThNo);
                    return false;
                }

                m_msQPlc._pBdb.Commit();
                return true;
            }
            catch (Exception ex)
            {
                m_msQPlc._pBdb.Rollback();
                MakeMsg_Error("[InsertEQMT_ERR_LOG]:: Error:PLC설비 에러 로깅 Exception 에러 실패 ", m_nThNo);
                return false;
            }
        }
        #endregion

        #region [UpdateSC_CMD_RQ_YN] :: SC_DATA의 CMD_RQ_YN = 'N'으로 업데이트
        public bool UpdateSC_CMD_RQ_YN(string CMD_RQ_ID)
        {
            try
            {
                m_msQPlc._pBdb.BeginTrans();

                strSql = "";
                strSql += CRLF + "UPDATE SC_DATA                               ";
                strSql += CRLF + "   SET CMD_RQ_YN = 'N'                       ";
                strSql += CRLF + "      ,WRITE_UPD_DT = " + DbLang.SYSDATE + " ";
                if (CMD_RQ_ID == "DELFK1")
                {
                    strSql += CRLF + "       ,ITN_LUGG_FK1 = '0'    ";
                }
                if (CMD_RQ_ID == "DELFK2")
                {
                    strSql += CRLF + "       ,ITN_LUGG_FK2 = '0'    ";
                }
                if (CMD_RQ_ID == "DELFK12")
                {
                    strSql += CRLF + "       ,ITN_LUGG_FK1 = '0'    ";
                    strSql += CRLF + "       ,ITN_LUGG_FK2 = '0'    ";
                }
                // @.작업자가 크레인 데이터를 지우면 크레인이 들고 있던 지시도 없는 것이다. 수령 대기를 푼다. (2026-12-10)
                if (CMD_RQ_ID == "DELFK1" || CMD_RQ_ID == "DELFK2" || CMD_RQ_ID == "DELFK12")
                {
                    strSql += CRLF + "       ,OD_RQ_FLAG = CASE WHEN OD_RQ_FLAG = 'F' THEN 'N' ELSE OD_RQ_FLAG END ";
                }
                strSql += CRLF + " WHERE WH_TYP = :WH_TYP           ";
                strSql += CRLF + "   AND PLC_NO = :PLC_NO           ";
                strSql += CRLF + "   AND SC_NO = :SC_NO             ";

                m_msQPlc._pBdb.mComMain.CommandType = CommandType.Text;
                m_msQPlc._pBdb.mComMain.Parameters.Clear();
                m_msQPlc._pBdb.mComMain.Parameters.Add("WH_TYP", DbLang.VARCHAR, 255).Value = m_strWh_typ;
                m_msQPlc._pBdb.mComMain.Parameters.Add("PLC_NO", DbLang.VARCHAR, 255).Value = m_strPlc_No;
                m_msQPlc._pBdb.mComMain.Parameters.Add("SC_NO", DbLang.VARCHAR, 255).Value = m_strScNo;
                nSelCnt = m_msQPlc._pBdb.ExcuteNonQry(strSql);

                if (nSelCnt < 0)
                {
                    m_msQPlc._pBdb.Rollback();
                    MakeMsg_Error("[UpdateSC_CMD_RQ_YN]:: Error:CMD_RQ_YN 변경 실패 ", m_nThNo);
                    return false;
                }

                m_msQPlc._pBdb.Commit();
                return true;
            }
            catch (Exception ex)
            {
                m_msQPlc._pBdb.Rollback();
                MakeMsg_Error("[UpdateSC_CMD_RQ_YN]:: Error:CMD_RQ_YN 변경 실패 ", m_nThNo);
                return false;
            }
        }
        #endregion

        #region [UpdateSC_OD_RQ_YN] :: SC_DATA의 OD_RQ_YN = 'N'으로 업데이트
        /*
         * @.지시 수령 확인 (2026-12-08)
         *
         *   OdTaken : 크레인이 읽어 준 작업번호가 지시한 번호인가.
         *     포크 사용 구분 0 = 포크#1 만 -> D112 / 1 = 포크#1,#2 -> D112 와 D122 둘 다 / 2 = 포크#2 만 -> D122
         *     (기존 ECS : 포크#1 번호를 보고, 트윈이면 포크#2 번호도 본다)
         */
        private bool OdTaken(int nUseFk, int nLuggFk1, int nLuggFk2)
        {
            if (nUseFk == 2) return (m_nRdLuggFk2 == nLuggFk2);
            if (nUseFk == 1) return (m_nRdLuggFk1 == nLuggFk1 && m_nRdLuggFk2 == nLuggFk2);
            return (m_nRdLuggFk1 == nLuggFk1);
        }

        private string OdRdText()
        {
            return "[크레인 작업번호 D112=" + m_nRdLuggFk1 + " D122=" + m_nRdLuggFk2 + ", 에러코드 D105=" + m_nRdErrCode.ToString("0000") + "]";
        }

        /*
         * ScPendingOrderCheck : 수령 대기(OD_RQ_FLAG 'F') 중인 지시를 지켜본다. (2026-12-10)
         *
         *   시간 제한은 없다. 크레인이 에러를 풀고 들고 있던 지시를 실행하는 것은 몇 분 뒤일 수 있다.
         *   대기는 D112 가 지시한 번호와 달라서 생긴 것이므로, 같아지는 순간이 곧 받은 순간이다.
         *   (작업중인 모습을 놓치고 완료만 보더라도 D112 는 그대로라 여기서 잡힌다. 완료 처리는 IO_SCH 가 전처럼 한다)
         */
        private void ScPendingOrderCheck()
        {
            string strTitle = "[ScPendingOrderCheck]";
            try
            {
                if (unchecked(Environment.TickCount - m_nPendChkTick) < 300) return;
                m_nPendChkTick = Environment.TickCount;

                DataTable dt = new DataTable();
                strSql = "";
                strSql += CRLF + "SELECT LUGG_NO_FK1_OD, LUGG_NO_FK2_OD, USE_FK_OD     ";
                strSql += CRLF + "  FROM SC_DATA                                       ";
                strSql += CRLF + " WHERE WH_TYP = :WH_TYP                              ";
                strSql += CRLF + "   AND PLC_NO = :PLC_NO                              ";
                strSql += CRLF + "   AND SC_NO  = :SC_NO                               ";
                strSql += CRLF + "   AND OD_RQ_FLAG = 'F'                              ";
                strSql += CRLF + "   AND OD_RQ_YN   = 'N'                              ";
                m_msQPlc._pBdb.mComMain.CommandType = CommandType.Text;
                m_msQPlc._pBdb.mComMain.Parameters.Clear();
                m_msQPlc._pBdb.mComMain.Parameters.Add("WH_TYP", DbLang.VARCHAR, 255).Value = m_strWh_typ;
                m_msQPlc._pBdb.mComMain.Parameters.Add("PLC_NO", DbLang.VARCHAR, 255).Value = m_strPlc_No;
                m_msQPlc._pBdb.mComMain.Parameters.Add("SC_NO", DbLang.VARCHAR, 255).Value = m_strScNo;
                if (m_msQPlc._pBdb.ExcuteQry(dt, strSql) <= 0) { m_nPendIdleTick = 0; return; }

                int nLugg1 = Convert.ToInt32("0" + dt.Rows[0]["LUGG_NO_FK1_OD"].ToString().Trim());
                int nLugg2 = Convert.ToInt32("0" + dt.Rows[0]["LUGG_NO_FK2_OD"].ToString().Trim());
                int nUseFk = Convert.ToInt32("0" + dt.Rows[0]["USE_FK_OD"].ToString().Trim());
                string strHead = strTitle + " SC_NO : [" + m_strScNo + "], 작업번호 : [" + nLugg1.ToString("0000") + "], ";

                if ((nLugg1 != 0 || nLugg2 != 0) && OdTaken(nUseFk, nLugg1, nLugg2))
                {
                    int nJob = CountWaitingJob(nLugg1, nLugg2);
                    if (nJob < 0) return;           // 조회 실패 - 다음에 다시
                    if (nJob > 0)
                    {
                        if (!UpdateSC_OD_RQ_YN(nLugg1.ToString("0000"), nLugg2.ToString("0000"))) return;
                        m_strLogMsg = strHead + "수령 대기하던 지시를 크레인이 받았다. " + OdRdText();
                    }
                    else
                    {
                        // 작업이 이미 정리됐다(강제완료 / 삭제). 내부 작업번호를 적으면 지울 사람이 없어 그 호기가 계속 막힌다.
                        if (!ClearPending()) return;
                        m_strLogMsg = strHead + "크레인이 이미 정리된 작업의 지시를 받았다. 내부 작업번호를 적지 않는다. " + OdRdText();
                    }
                    m_nOdFailCount = 0;
                    m_nPendIdleTick = 0;
                    MakeMsg_Imp(m_strLogMsg, m_nThNo);
                    InsertWcsLogPgr(m_strScNo, m_strLogMsg);
                    return;
                }

                if (!m_bRdIdle) { m_nPendIdleTick = 0; return; }
                if (m_nPendIdleTick == 0) { m_nPendIdleTick = Environment.TickCount | 1; return; }
                if (unchecked(Environment.TickCount - m_nPendIdleTick) < m_nOdReleaseMs) return;

                if (!ClearPending()) return;
                m_nPendIdleTick = 0;
                m_strLogMsg = strHead + "크레인이 정상 대기인데 받지 않았다. 지시를 들고 있지 않은 것으로 보고 대기를 푼다. 다시 지시한다. " + OdRdText();
                MakeMsg_Error(m_strLogMsg, m_nThNo);
                InsertWcsLogPgr(m_strScNo, m_strLogMsg);
            }
            catch (Exception ex)
            {
                MakeMsg_Error(strTitle + " " + m_strScNo + " Exception Error " + ex.Message, m_nThNo);
            }
        }

        // 그 작업번호의 작업이 아직 지시를 기다리는 중인가. -1 = 조회 실패
        private int CountWaitingJob(int nLugg1, int nLugg2)
        {
            DataTable dt = new DataTable();
            strSql = "";
            strSql += CRLF + "SELECT LUGG_NO FROM JOB_MST                          ";
            strSql += CRLF + " WHERE WH_TYP = :WH_TYP                              ";
            strSql += CRLF + "   AND JOB_STATUS IN ('10', '11', '20', '21')        ";
            strSql += CRLF + "   AND LTRIM(BTRIM(LUGG_NO), '0') IN (:LUGG1, :LUGG2) ";
            m_msQPlc._pBdb.mComMain.CommandType = CommandType.Text;
            m_msQPlc._pBdb.mComMain.Parameters.Clear();
            m_msQPlc._pBdb.mComMain.Parameters.Add("WH_TYP", DbLang.VARCHAR, 255).Value = m_strWh_typ;
            m_msQPlc._pBdb.mComMain.Parameters.Add("LUGG1", DbLang.VARCHAR, 255).Value = (nLugg1 == 0 ? "-" : nLugg1.ToString());
            m_msQPlc._pBdb.mComMain.Parameters.Add("LUGG2", DbLang.VARCHAR, 255).Value = (nLugg2 == 0 ? "-" : nLugg2.ToString());
            return m_msQPlc._pBdb.ExcuteQry(dt, strSql);
        }

        private bool ClearPending()
        {
            try
            {
                m_msQPlc._pBdb.BeginTrans();
                strSql = "";
                strSql += CRLF + "UPDATE SC_DATA SET OD_RQ_FLAG = 'N'                  ";
                strSql += CRLF + " WHERE WH_TYP = :WH_TYP                              ";
                strSql += CRLF + "   AND PLC_NO = :PLC_NO                              ";
                strSql += CRLF + "   AND SC_NO  = :SC_NO                               ";
                strSql += CRLF + "   AND OD_RQ_FLAG = 'F'                              ";
                m_msQPlc._pBdb.mComMain.CommandType = CommandType.Text;
                m_msQPlc._pBdb.mComMain.Parameters.Clear();
                m_msQPlc._pBdb.mComMain.Parameters.Add("WH_TYP", DbLang.VARCHAR, 255).Value = m_strWh_typ;
                m_msQPlc._pBdb.mComMain.Parameters.Add("PLC_NO", DbLang.VARCHAR, 255).Value = m_strPlc_No;
                m_msQPlc._pBdb.mComMain.Parameters.Add("SC_NO", DbLang.VARCHAR, 255).Value = m_strScNo;
                if (m_msQPlc._pBdb.ExcuteNonQry(strSql) < 0) { m_msQPlc._pBdb.Rollback(); return false; }
                m_msQPlc._pBdb.Commit();
                return true;
            }
            catch (Exception ex)
            {
                m_msQPlc._pBdb.Rollback();
                MakeMsg_Error("[ClearPending] " + ex.Message, m_nThNo);
                return false;
            }
        }

        /*
         * LogErr0203 : 0203 이 뜬 순간의 상황을 남긴다. (2026-12-10)
         *   1) 바로 앞 지시  2) 지금 지시  3) 크레인 상태와 D111 ~ D130  4) 그 호기 작업대(H/S)의 CV 상태
         *   파일 로그와 WCS 로그(DB) 양쪽에 남긴다. DB 로그는 한 줄이 255 자를 넘으면 잘리므로 나눠 쓴다.
         */
        private void LogErr0203()
        {
            try
            {
                string strLugg = (m_strCurOrderLugg != "" ? m_strCurOrderLugg : m_nRdLuggFk1.ToString("0000"));

                // 같은 지시가 풀렸다가 다시 0203 이 되기를 되풀이하면 60초에 한 번만 남긴다.
                if (m_strDiagOrder == m_strCurOrder && m_nDiagTick != 0 && unchecked(Environment.TickCount - m_nDiagTick) < 60000)
                    return;
                m_strDiagOrder = m_strCurOrder;
                m_nDiagTick = Environment.TickCount | 1;

                WriteDiag(1, strLugg, "바로 앞 지시 : " + (m_strPrevOrder != "" ? m_strPrevOrder : "기록 없음 (SC TASK 를 켠 뒤 첫 지시)"));
                WriteDiag(2, strLugg, "지금 지시 : " + (m_strCurOrder != "" ? m_strCurOrder : "기록 없음 (SC TASK 를 켠 뒤 지시한 적 없음)"));

                StringBuilder sb = new StringBuilder();
                sb.Append("크레인 온라인=" + ((m_byRdRaw[1] << 8) + m_byRdRaw[0]) + " 자동=" + m_byRdRaw[10] + " 동작=" + Word(101) + " 액티브=" + Word(109)
                        + " 완료=" + Word(110) + " 화물=" + m_byRdRaw[11] + " 주행=" + Word(102) + " 승강=" + Word(103) + " 에러=" + Word(105).ToString("0000")
                        + " D111~130=");
                for (int d = 111; d <= 130; d++)
                    sb.Append((d == 111 ? "" : ",") + Word(d));
                WriteDiag(3, strLugg, sb.ToString());

                DataTable dt = new DataTable();
                strSql = "";
                strSql += CRLF + "SELECT H.HS_NO, H.HS_MC_NO, C.SENSOR0_DATA_RD, C.LUGG_NO_RD, C.JOB_TYP_RD, C.AUTO_MODE_RD, C.ERROR_CODE ";
                strSql += CRLF + "     , C.STOHS_READY_RD, C.RETHS_READY_RD, C.TR_PAUSE_RD, C.TR_PAUSE_OD ";
                strSql += CRLF + "  FROM SC_HS_DEF H                                                      ";
                strSql += CRLF + "  LEFT JOIN CV_DATA C ON C.WH_TYP = H.WH_TYP AND C.MC_NO = H.HS_MC_NO    ";
                strSql += CRLF + " WHERE H.WH_TYP = :WH_TYP AND H.SC_NO = :SC_NO                          ";
                strSql += CRLF + " ORDER BY H.HS_NO                                                       ";
                m_msQPlc._pBdb.mComMain.CommandType = CommandType.Text;
                m_msQPlc._pBdb.mComMain.Parameters.Clear();
                m_msQPlc._pBdb.mComMain.Parameters.Add("WH_TYP", DbLang.VARCHAR, 255).Value = m_strWh_typ;
                m_msQPlc._pBdb.mComMain.Parameters.Add("SC_NO", DbLang.VARCHAR, 255).Value = m_strScNo;
                int nCnt = m_msQPlc._pBdb.ExcuteQry(dt, strSql);

                // 한 줄(250자)에 네 작업대가 들어가게 짧게 쓴다. 번호 1:1층입고 2:1층출고 3:3층입고 4:3층출고
                StringBuilder sbHs = new StringBuilder("H/S");
                for (int i = 0; i < nCnt; i++)
                {
                    DataRow r = dt.Rows[i];
                    sbHs.Append(" | " + r["HS_NO"].ToString().Trim().TrimStart('0') + ":TR" + r["HS_MC_NO"].ToString().Trim()
                              + " 센서" + Num(r["SENSOR0_DATA_RD"]) + " 작번" + Num(r["LUGG_NO_RD"])
                              + " 자동" + Num(r["AUTO_MODE_RD"]) + " 에러" + Num(r["ERROR_CODE"])
                              + " 입고R" + Num(r["STOHS_READY_RD"]) + " 출고R" + Num(r["RETHS_READY_RD"])
                              + " 정지" + Num(r["TR_PAUSE_RD"]) + "/" + Num(r["TR_PAUSE_OD"]));
                }
                if (nCnt <= 0) sbHs.Append(" | 조회 결과 없음");
                WriteDiag(4, strLugg, sbHs.ToString());
            }
            catch (Exception ex)
            {
                MakeMsg_Error("[LogErr0203] " + m_strScNo + " " + ex.Message, m_nThNo);
            }
        }

        // 앞의 0 을 뗀 값. 비었으면 "-"
        private static string Num(object o)
        {
            string s = (o == null || o == DBNull.Value) ? "" : o.ToString().Trim();
            if (s == "") return "-";
            string t = s.TrimStart('0');
            return t == "" ? "0" : t;
        }

        // 방금 읽은 크레인 값의 D(n). D95 부터 읽었다.
        private int Word(int nD)
        {
            int i = (nD - 95) * 2;
            return (m_byRdRaw[i + 1] << 8) + m_byRdRaw[i];
        }

        private void WriteDiag(int nPart, string strLugg, string strBody)
        {
            const int MAX = 250;
            string strHead = "[0203 기록 " + nPart + "/4] SC " + m_strScNo + " 작업번호 : [" + strLugg + "] ";
            int nPos = 0;
            while (nPos < strBody.Length)
            {
                string strMsg = strHead + (nPos == 0 ? "" : "(이어서) ");
                int nLen = Math.Min(MAX - strMsg.Length, strBody.Length - nPos);
                strMsg += strBody.Substring(nPos, nLen);
                nPos += nLen;
                MakeMsg_Error(strMsg, m_nThNo);
                InsertWcsLogPgr(m_strScNo, strMsg);
            }
        }

        /*
         * UpdateSC_OD_REJECT : 크레인이 지시를 받지 않았다.
         *   OD_RQ_YN 을 'N' 으로 내려 같은 지시를 다시 쓰지 않게 하고, OD_RQ_FLAG 를 'F' 로 적는다.
         *   내부 작업번호(ITN_LUGG_FK1/2)는 건드리지 않는다. (크레인이 들고 있지 않은 번호를 적지 않는다)
         *   'F' 는 "수령 대기" 다. 작업 상태는 지시 전 그대로이고, 그동안 이 호기에는 새 지시가 나가지 않는다.
         *   ScPendingOrderCheck 가 계속 지켜보다가 푼다. (2026-12-10. 전에는 IO_SCH 가 작업을 되돌리고 바로 지웠다)
         */
        public bool UpdateSC_OD_REJECT()
        {
            try
            {
                m_msQPlc._pBdb.BeginTrans();

                strSql = "";
                strSql += CRLF + "UPDATE SC_DATA                                ";
                strSql += CRLF + "   SET OD_RQ_YN      = 'N'                    ";
                strSql += CRLF + "       ,OD_RQ_FLAG   = 'F'                    ";
                strSql += CRLF + "       ,WRITE_UPD_DT = " + DbLang.SYSDATE + " ";
                strSql += CRLF + " WHERE WH_TYP = :WH_TYP                       ";
                strSql += CRLF + "   AND PLC_NO = :PLC_NO                       ";
                strSql += CRLF + "   AND SC_NO = :SC_NO                         ";

                m_msQPlc._pBdb.mComMain.CommandType = CommandType.Text;
                m_msQPlc._pBdb.mComMain.Parameters.Clear();
                m_msQPlc._pBdb.mComMain.Parameters.Add("WH_TYP", DbLang.VARCHAR, 255).Value = m_strWh_typ;
                m_msQPlc._pBdb.mComMain.Parameters.Add("PLC_NO", DbLang.VARCHAR, 255).Value = m_strPlc_No;
                m_msQPlc._pBdb.mComMain.Parameters.Add("SC_NO", DbLang.VARCHAR, 255).Value = m_strScNo;
                nSelCnt = m_msQPlc._pBdb.ExcuteNonQry(strSql);

                if (nSelCnt < 0)
                {
                    m_msQPlc._pBdb.Rollback();
                    MakeMsg_Error("[UpdateSC_OD_REJECT]:: Error:OD_RQ_FLAG 변경 실패 ", m_nThNo);
                    return false;
                }

                m_msQPlc._pBdb.Commit();
                return true;
            }
            catch (Exception)
            {
                m_msQPlc._pBdb.Rollback();
                MakeMsg_Error("[UpdateSC_OD_REJECT]:: Error:OD_RQ_FLAG 변경 실패 ", m_nThNo);
                return false;
            }
        }

        /*
         * UpdateSC_CMD_EMERGENCY : 비상정지 요청을 적는다. 다음 바퀴에 SC_CMD_RQ_YN 이 D199 에 1 을 쓴다.
         *   앞 명령이 아직 남아 있어도 비상정지가 먼저이므로 덮어쓴다.
         */
        public bool UpdateSC_CMD_EMERGENCY()
        {
            try
            {
                strSql = "";
                strSql += CRLF + "UPDATE SC_DATA                                ";
                strSql += CRLF + "   SET CMD_RQ_ID     = 'EMERGENCY'            ";
                strSql += CRLF + "       ,CMD_RQ_YN    = 'Y'                    ";
                strSql += CRLF + " WHERE WH_TYP = :WH_TYP                       ";
                strSql += CRLF + "   AND PLC_NO = :PLC_NO                       ";
                strSql += CRLF + "   AND SC_NO = :SC_NO                         ";

                m_msQPlc._pBdb.mComMain.CommandType = CommandType.Text;
                m_msQPlc._pBdb.mComMain.Parameters.Clear();
                m_msQPlc._pBdb.mComMain.Parameters.Add("WH_TYP", DbLang.VARCHAR, 255).Value = m_strWh_typ;
                m_msQPlc._pBdb.mComMain.Parameters.Add("PLC_NO", DbLang.VARCHAR, 255).Value = m_strPlc_No;
                m_msQPlc._pBdb.mComMain.Parameters.Add("SC_NO", DbLang.VARCHAR, 255).Value = m_strScNo;
                return (m_msQPlc._pBdb.ExcuteNonQry(strSql) > 0);
            }
            catch (Exception)
            {
                return false;
            }
        }

        public bool UpdateSC_OD_RQ_YN(string pITN_LUGG_FK1, string pITN_LUGG_FK2)
        {
            try
            {
                m_msQPlc._pBdb.BeginTrans();

                strSql = "";
                strSql += CRLF + "UPDATE SC_DATA                                ";
                strSql += CRLF + "   SET OD_RQ_YN      = 'N'                    ";
                strSql += CRLF + "       ,ITN_LUGG_FK1 = :ITN_LUGG_FK1          ";
                strSql += CRLF + "       ,ITN_LUGG_FK2 = :ITN_LUGG_FK2          ";
                strSql += CRLF + "       ,WRITE_UPD_DT = " + DbLang.SYSDATE + " ";
                strSql += CRLF + "       ,OD_RQ_FLAG   = 'A'                    ";   // 받았다. IO_SCH 가 작업을 21 로 올리고 지운다 (2026-12-10)
                strSql += CRLF + " WHERE WH_TYP = :WH_TYP                       ";
                strSql += CRLF + "   AND PLC_NO = :PLC_NO                       ";
                strSql += CRLF + "   AND SC_NO = :SC_NO                         ";

                m_msQPlc._pBdb.mComMain.CommandType = CommandType.Text;
                m_msQPlc._pBdb.mComMain.Parameters.Clear();
                m_msQPlc._pBdb.mComMain.Parameters.Add("ITN_LUGG_FK1", DbLang.VARCHAR, 255).Value = pITN_LUGG_FK1;
                m_msQPlc._pBdb.mComMain.Parameters.Add("ITN_LUGG_FK2", DbLang.VARCHAR, 255).Value = pITN_LUGG_FK2;
                m_msQPlc._pBdb.mComMain.Parameters.Add("WH_TYP", DbLang.VARCHAR, 255).Value = m_strWh_typ;
                m_msQPlc._pBdb.mComMain.Parameters.Add("PLC_NO", DbLang.VARCHAR, 255).Value = m_strPlc_No;
                m_msQPlc._pBdb.mComMain.Parameters.Add("SC_NO", DbLang.VARCHAR, 255).Value = m_strScNo;
                nSelCnt = m_msQPlc._pBdb.ExcuteNonQry(strSql);

                if (nSelCnt < 0)
                {
                    m_msQPlc._pBdb.Rollback();
                    MakeMsg_Error("[UpdateSC_OD_RQ_YN]:: Error:OD_RQ_YN 변경 실패 ", m_nThNo);
                    return false;
                }

                m_msQPlc._pBdb.Commit();
                return true;
            }
            catch (Exception ex)
            {
                m_msQPlc._pBdb.Rollback();
                MakeMsg_Error("[UpdateSC_OD_RQ_YN]:: Error:OD_RQ_YN 변경 실패 ", m_nThNo);
                return false;
            }
        }
        #endregion
    }
}
