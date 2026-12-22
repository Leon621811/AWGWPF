using System;
using System.Runtime.InteropServices;

namespace Leetro
{
    /// <summary>
    /// 乐创 LtMcLv1P1.dll 的原始 P/Invoke 声明（保留自官方 SDK，供低层直接调用参考）。
    /// 实际业务代码已改走 Services/LeChuangMotionCardService 与 Motion/IAxisMotionService 中的封装，
    /// 本类仅作为 API 签名与厂商手册的对照留存，一般不要在新代码中直接使用。
    /// 所有函数返回 Int32：≥0 通常表示成功或有效值，负值需查手册/错误码。
    /// </summary>
    public class LtMcLv1P1
    {
        [DllImport("LtMcLv1P1.dll", EntryPoint = "auto_set", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 auto_set();

        [DllImport("LtMcLv1P1.dll", EntryPoint = "init_board", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 init_board();

        [DllImport("LtMcLv1P1.dll", EntryPoint = "load_configfile", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 load_configfile(int Card, byte[] FileName);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "exit_set", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 exit_set();


        [DllImport("LtMcLv1P1.dll", EntryPoint = "set_outmode", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 set_outmode(int Axis, int Mode, int Logic);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "set_home_mode", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 set_home_mode(int Axis, int Mode);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "set_dir", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 set_dir(int Axis, int Dir);


        [DllImport("LtMcLv1P1.dll", EntryPoint = "enable_el", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 enable_el(int Axis, int Flag);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "enable_org", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 enable_org(int Axis, int Flag);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "enable_alm", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 enable_alm(int Axis, int Flag);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "set_el_logic", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 set_el_logic(int Axis, int Flag);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "set_org_logic", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 set_org_logic(int Axis, int Flag);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "set_alm_logic", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 set_alm_logic(int Axis, int Flag);


        [DllImport("LtMcLv1P1.dll", EntryPoint = "enable_card_alm", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 enable_card_alm(int Card, int Flag);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "set_card_alm_logic", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 set_card_alm_logic(int Card, int Flag);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "check_card_alarm", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 check_card_alarm(int Card);


        [DllImport("LtMcLv1P1.dll", EntryPoint = "set_encoder_mode", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 set_encoder_mode(int Axis, int Mode, int Multip, int CountUnit, int CountDir);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "set_encoder", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 set_encoder(int Axis, int EncoderCount);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "get_encoder", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 get_encoder(int Axis, out int Count);


        [DllImport("LtMcLv1P1.dll", EntryPoint = "set_maxspeed", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 set_maxspeed(int Axis, double Speed);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "set_conspeed", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 set_conspeed(int Axis, double Speed);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "set_profile", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 set_profile(int Axis, double Vl, double Vh, double Ad, double Dc);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "set_s_curve", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 set_s_curve(int Axis, int Mode);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "set_s_section", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 set_s_section(int Axis, double AccelSec, double DecelSec);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "set_vector_conspeed", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 set_vector_conspeed(double Conspeed);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "set_vector_profile", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 set_vector_profile(double VecVl, double VecVh, double VecAd, double VecDc);


        [DllImport("LtMcLv1P1.dll", EntryPoint = "con_pmove", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 con_pmove(int Axis, double Step);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "con_pmove_to", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 con_pmove_to(int Axis, double Step);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "con_pmove2", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 con_pmove2(int Axis1, double Step1, int Axis2, double Step2);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "con_pmove3", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 con_pmove3(int Axis1, double Step1, int Axis2, double Step2, int Axis3, double Step3);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "con_pmove4", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 con_pmove4(int Axis1, double Step1, int Axis2, double Step2, int Axis3, double Step3, int Axis4, double Step4);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "fast_pmove", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 fast_pmove(int Axis, double Step);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "fast_pmove_to", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 fast_pmove_to(int Axis, double Step);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "fast_pmove2", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 fast_pmove2(int Axis1, double Step1, int Axis2, double Step2);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "fast_pmove3", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 fast_pmove3(int Axis1, double Step1, int Axis2, double Step2, int Axis3, double Step3);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "fast_pmove4", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 fast_pmove4(int Axis1, double Step1, int Axis2, double Step2, int Axis3, double Step3, int Axis4, double Step4);


        [DllImport("LtMcLv1P1.dll", EntryPoint = "con_vmove", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 con_vmove(int Axis, int Dir);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "con_vmove2", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 con_vmove2(int Axis1, int Dir1, int Axis2, int Dir2);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "con_vmove3", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 con_vmove3(int Axis1, int Dir1, int Axis2, int Dir2, int Axis3, int Dir3);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "con_vmove4", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 con_vmove4(int Axis1, int Dir1, int Axis2, int Dir2, int Axis3, int Dir3, int Axis4, int Dir4);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "fast_vmove", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 fast_vmove(int Axis, int Dir);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "fast_vmove2", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 fast_vmove2(int Axis1, int Dir1, int Axis2, int Dir2);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "fast_vmove3", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 fast_vmove3(int Axis1, int Dir1, int Axis2, int Dir2, int Axis3, int Dir3);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "fast_vmove4", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 fast_vmove4(int Axis1, int Dir1, int Axis2, int Dir2, int Axis3, int Dir3, int Axis4, int Dir4);


        [DllImport("LtMcLv1P1.dll", EntryPoint = "con_hmove", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 con_hmove(int Axis, int Dir);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "con_hmove2", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 con_hmove2(int Axis1, int Dir1, int Axis2, int Dir2);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "con_hmove3", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 con_hmove3(int Axis1, int Dir1, int Axis2, int Dir2, int Axis3, int Dir3);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "con_hmove4", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 con_hmove4(int Axis1, int Dir1, int Axis2, int Dir2, int Axis3, int Dir3, int Axis4, int Dir4);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "fast_hmove", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 fast_hmove(int Axis, int Dir);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "fast_hmove2", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 fast_hmove2(int Axis1, int Dir1, int Axis2, int Dir2);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "fast_hmove3", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 fast_hmove3(int Axis1, int Dir1, int Axis2, int Dir2, int Axis3, int Dir3);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "fast_hmove4", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 fast_hmove4(int Axis1, int Dir1, int Axis2, int Dir2, int Axis3, int Dir3, int Axis4, int Dir4);



        [DllImport("LtMcLv1P1.dll", EntryPoint = "con_line2", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 con_line2(int Axis1, double Step1, int Axis2, double Step2);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "con_line3", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 con_line3(int Axis1, double Step1, int Axis2, double Step2, int Axis3, double Step3);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "con_line4", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 con_line4(int Axis1, double Step1, int Axis2, double Step2, int Axis3, double Step3, int Axis4, double Step4);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "con_line2_to", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 con_line2_to(int Axis1, int Axis2, double Step1, double Step2);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "con_line3_to", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 con_line3_to(int Axis1, int Axis2, int Axis3, double Step1, double Step2, double Step3);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "con_line4_to", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 con_line4_to(int Axis1, int Axis2, int Axis3, int Axis4, double Step1, double Step2, double Step3, double Step4);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "fast_line2", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 fast_line2(int Axis1, double Step1, int Axis2, double Step2);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "fast_line3", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 fast_line3(int Axis1, double Step1, int Axis2, double Step2, int Axis3, double Step3);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "fast_line4", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 fast_line4(int Axis1, double Step1, int Axis2, double Step2, int Axis3, double Step3, int Axis4, double Step4);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "fast_line2_to", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 fast_line2_to(int Axis1, int Axis2, double Step1, double Step2);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "fast_line3_to", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 fast_line3_to(int Axis1, int Axis2, int Axis3, double Step1, double Step2, double Step3);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "fast_line4_to", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 fast_line4_to(int Axis1, int Axis2, int Axis3, int Axis4, double Step1, double Step2, double Step3, double Step4);


        [DllImport("LtMcLv1P1.dll", EntryPoint = "sudden_stop", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 sudden_stop(int Axis);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "sudden_stop2", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 sudden_stop2(int Axis1, int Axis2);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "sudden_stop3", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 sudden_stop3(int Axis1, int Axis2, int Axis3);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "sudden_stop4", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 sudden_stop4(int Axis1, int Axis2, int Axis3, int Axis4);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "decel_stop", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 decel_stop(int Axis);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "decel_stop2", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 decel_stop2(int Axis1, int Axis2);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "decel_stop3", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 decel_stop3(int Axis1, int Axis2, int Axis3);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "decel_stop4", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 decel_stop4(int Axis1, int Axis2, int Axis3, int Axis4);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "move_pause", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 move_pause(int Axis);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "move_resume", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 move_resume(int Axis);


        [DllImport("LtMcLv1P1.dll", EntryPoint = "set_abs_pos", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 set_abs_pos(int Axis, double Pos);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "reset_pos", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 reset_pos(int Axis);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "get_abs_pos", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 get_abs_pos(int Axis, out double Pos);


        [DllImport("LtMcLv1P1.dll", EntryPoint = "check_status", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 check_status(int Axis);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "get_cur_dir", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 get_cur_dir(int Axis);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "check_done", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 check_done(int Axis);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "get_rate", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Double get_rate(int Axis);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "get_max_axe", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 get_max_axe();

        [DllImport("LtMcLv1P1.dll", EntryPoint = "get_board_num", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 get_board_num();

        [DllImport("LtMcLv1P1.dll", EntryPoint = "get_axe", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 get_axe(int Card);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "get_conspeed", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Double get_conspeed(int Axis);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "get_profile", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 get_profile(int Axis, out double Vl, out double Vh, out double Ad, out double Dc);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "get_vector_conspeed", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Double get_vector_conspeed();

        [DllImport("LtMcLv1P1.dll", EntryPoint = "get_vector_profile", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 get_vector_profile(out double VecVl, out double VecVh, out double VecAd, out double VecDc);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "check_limit", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 check_limit(int Axis);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "check_home", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 check_home(int Axis);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "check_alarm", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 check_alarm(int Axis);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "check_sfr", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 check_sfr(int Card);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "check_sfr_ex", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 check_sfr_ex(int Card, out int Num, uint[] Status); 

        [DllImport("LtMcLv1P1.dll", EntryPoint = "check_sfr_bit", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 check_sfr_bit(int Card, int BitNo);


        [DllImport("LtMcLv1P1.dll", EntryPoint = "checkin_axis_INP", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 checkin_axis_INP(int Axis);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "checkin_axis_SRDY", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 checkin_axis_SRDY(int Axis);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "outport_bit_RST", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 outport_bit_RST(int Axis, int Status);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "outport_bit_SEVERON", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 outport_bit_SEVERON(int Axis, int Status);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "outport_bit_CL", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 outport_bit_CL(int Axis, int Status);


        [DllImport("LtMcLv1P1.dll", EntryPoint = "checkin_byte", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 checkin_byte(int Card);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "checkin_byte_ex", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 checkin_byte_ex(int Card, out uint Status);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "checkin_bit", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 checkin_bit(int Card, int BitNo);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "set_geInputLogic", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 set_geInputLogic(int Card, int BitNo, int Flag);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "get_geInputLogicStatus", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 get_geInputLogicStatus(int Card, int BitNo);


        [DllImport("LtMcLv1P1.dll", EntryPoint = "outport_byte", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 outport_byte(int Card, uint Data);//

        [DllImport("LtMcLv1P1.dll", EntryPoint = "outport_byte_ex", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 outport_byte_ex(int Card, uint Data);//

        [DllImport("LtMcLv1P1.dll", EntryPoint = "outport_bit", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 outport_bit(int Card, int BitNo, int Status);


        [DllImport("LtMcLv1P1.dll", EntryPoint = "check_outport_status", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 check_outport_status(int Card);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "check_exoutport_status", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 check_exoutport_status(int Card);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "check_outport_status_ex", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 check_outport_status_ex(int Card, out uint Status);


        [DllImport("LtMcLv1P1.dll", EntryPoint = "checkin_ai", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 checkin_ai(int Card, int BitNo, out int Value);


        [DllImport("LtMcLv1P1.dll", EntryPoint = "start_backlash", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 start_backlash(int Axis);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "end_backlash", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 end_backlash(int Axis);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "set_backlash", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 set_backlash(int Axis, double Blash);


        [DllImport("LtMcLv1P1.dll", EntryPoint = "change_speed", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 change_speed(int Axis, double Speed);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "change_pos", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 change_pos(int Axis, double Pos);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "change_pos_to", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 change_pos_to(int Axis, double Pos);


        [DllImport("LtMcLv1P1.dll", EntryPoint = "set_compare_outport", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 set_compare_outport(int Axis, int CmpOut);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "start_comparePulse", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 start_comparePulse(int Axis, int PulseType, int Level, int Time);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "start_compareData", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 start_compareData(int Axis, int Source, int PulseType, int startlevel, int Time, int[] Buf, int Count);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "start_compareLinear", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 start_compareLinear(int Axis, int Source, int StartPos, int RepeaTimes, int Interval, int Time);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "get_compareStatus", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 get_compareStatus(int Axis, out int Count);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "compare_stop", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 compare_stop(int Axis);


        [DllImport("LtMcLv1P1.dll", EntryPoint = "check_IC", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 check_IC(int Card);
       
        [DllImport("LtMcLv1P1.dll", EntryPoint = "get_sn", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 get_sn(int Card, byte[] Sn, int SnSize, out int RtnNum);


        [DllImport("LtMcLv1P1.dll", EntryPoint = "get_lib_ver", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 get_lib_ver(out int Major, out int Minor1, out int Minor2);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "get_sys_ver", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 get_sys_ver(out int Major, out int Minor1, out int Minor2);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "get_sys_ver_ex", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 get_sys_ver_ex(int Card, out int Major, out int Minor1, out int Minor2);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "get_card_ver", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 get_card_ver(int Card, out int Type, out int Major, out int Minor1, out int Minor2);


        [DllImport("LtMcLv1P1.dll", EntryPoint = "get_err", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 get_err(int Index, out int Data);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "get_last_err", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 get_last_err();

        [DllImport("LtMcLv1P1.dll", EntryPoint = "reset_err", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 reset_err();


        [DllImport("LtMcLv1P1.dll", EntryPoint = "read_log", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 read_log(int Index, out byte LogType, out uint Log, byte[] AttachInfo, out uint InfoLenBytes);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "set_leadscrew_comp", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 set_leadscrew_comp(int Axis, int Num, double StartPos, double LenPos, double[] CompPos, double[] CompNeg);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "enable_leadscrew_comp", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 enable_leadscrew_comp(int Axis, int Enable);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "enable_handwheel", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 enable_handwheel(int Axis, int Mul, int Mode);


        [DllImport("LtMcLv1P1.dll", EntryPoint = "enable_lock_enc", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 enable_lock_enc(int Axis, int Flag, int Mode);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "get_locked_flag", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 get_locked_flag(int Axis);
      
        [DllImport("LtMcLv1P1.dll", EntryPoint = "get_locked_encoder", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 get_locked_encoder(int Axis, int Num, out int Enc);



        [DllImport("LtMcLv1P1.dll", EntryPoint = "set_input_filter", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 set_input_filter(int Card, int BitNo, int Time);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "set_special_input_filter", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 set_special_input_filter(int Card, int BitNo, int Time);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "read_input_filter", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 read_input_filter(int Card, int BitNo, out int Time);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "read_special_input_filter", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 read_special_input_filter(int Card, int BitNo, out int Time);


        [DllImport("LtMcLv1P1.dll", EntryPoint = "write_password_flash", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 write_password_flash(int Card, int No, uint Data, uint Password);//

        [DllImport("LtMcLv1P1.dll", EntryPoint = "read_password_flash", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 read_password_flash(int Card, int No, out uint Data, uint Password);//

        [DllImport("LtMcLv1P1.dll", EntryPoint = "clear_password_flash", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 clear_password_flash(int Card, uint Password);//

        [DllImport("LtMcLv1P1.dll", EntryPoint = "write_flash", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 write_flash(int Card, int Piece, int No, uint Data);//

        [DllImport("LtMcLv1P1.dll", EntryPoint = "read_flash", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 read_flash(int Card, int Piece, int No, out uint Data); //

        [DllImport("LtMcLv1P1.dll", EntryPoint = "clear_flash", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 clear_flash(int Card, int Piece);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "keep_card_status", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static int keep_card_status(int cardno, int flag);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "read_axis_RST", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static int read_axis_RST(int Axis, out int Status);

        [DllImport("LtMcLv1P1.dll", EntryPoint = "read_axis_SEVERON", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public extern static int read_axis_SEVERON(int Axis, out int Status);
    }

}




