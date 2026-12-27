package io.github.artyom0241.lapdance;

import org.json.JSONArray;
import org.json.JSONException;

import java.io.BufferedInputStream;
import java.io.IOException;
import java.io.InputStream;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.Socket;
import java.nio.charset.StandardCharsets;

final class LiveConnection {
    static final int DEFAULT_PORT=48173, NO_GEAR=Integer.MIN_VALUE;
    private static final String[] GAMES={"iRacing","Richard Burns Rally / RSF","Assetto Corsa","Live for Speed"};

    enum State { IDLE, CONNECTING, CONNECTED, REJECTED, LOST }
    private volatile Snapshot snapshot=new Snapshot(State.IDLE,null);
    private Socket socket;
    private int connection;

    Snapshot current() { return snapshot; }

    static final class Snapshot {
        final State state;
        final Frame frame;
        Snapshot(State state,Frame frame) { this.state=state; this.frame=frame; }
    }

    static final class Frame {
        final int game,gear;
        final double speed,rpm,gas,brake,clutch,steering;
        final boolean axleSlip;
        final double frontSlip,rearSlip;
        private Frame(JSONArray data) throws JSONException {
            game=data.getInt(0);
            axleSlip=data.length()==10 && game==0;
            if ((!axleSlip && data.length()!=8) || game<0 || game>=GAMES.length) throw new JSONException("Unknown telemetry packet");
            speed=number(data,1,0,1000); rpm=number(data,2,0,50000);
            double selected=number(data,3,-1,14);
            gear=Double.isNaN(selected) || selected!=Math.rint(selected) ? NO_GEAR : (int)selected;
            gas=number(data,4,0,1); brake=number(data,5,0,1); clutch=number(data,6,0,1);
            steering=number(data,7,game==0 ? -1500 : -1.02,game==0 ? 1500 : 1.02);
            frontSlip=axleSlip ? number(data,8,-180,180) : Double.NaN;
            rearSlip=axleSlip ? number(data,9,-90,90) : Double.NaN;
        }
        String simulator() { return GAMES[game]; }
        boolean receiving() { return Double.isFinite(speed) || Double.isFinite(rpm); }
        private static double number(JSONArray row,int index,double min,double max) {
            double value=row.optDouble(index,Double.NaN);
            return value>=min && value<=max ? value : Double.NaN;
        }
    }

    synchronized void open(String address,String code) {
        InetSocketAddress endpoint=endpoint(address);
        if (!code.matches("[0-9]{6}")) throw new IllegalArgumentException("pairing code");
        close();
        final int id=connection;
        final Socket peer=new Socket();
        socket=peer;
        snapshot=new Snapshot(State.CONNECTING,null);
        new Thread(() -> receive(peer,endpoint,code,id),"Lap Dance live receiver").start();
    }

    synchronized void close() {
        connection++;
        if (socket!=null) try { socket.close(); } catch (IOException ignored) {}
        socket=null;
        snapshot=new Snapshot(State.IDLE,null);
    }

    private void receive(Socket peer,InetSocketAddress endpoint,String code,int id) {
        try {
            if (receiveProtocol(peer,endpoint,code,id,true)) return;
            Socket legacy;
            synchronized (this) {
                if (id!=connection) return;
                legacy=new Socket();
                socket=legacy;
            }
            receiveProtocol(legacy,endpoint,code,id,false);
        } catch (IOException | JSONException failure) {
            post(id,State.LOST,null);
        } finally {
            synchronized (this) { if (id==connection) socket=null; }
        }
    }

    // Older Windows builds reject the newer hello, then accept the original one.
    private boolean receiveProtocol(Socket peer,InetSocketAddress endpoint,String code,int id,boolean slip)
            throws IOException,JSONException {
        try (Socket active=peer) {
            active.connect(endpoint,4000);
            active.setSoTimeout(4000);
            active.setTcpNoDelay(true);
            active.getOutputStream().write(((slip ? "LL2 " : "LL1 ")+code+"\n").getBytes(StandardCharsets.US_ASCII));
            try (InputStream input=new BufferedInputStream(active.getInputStream(),1024)) {
                String reply=line(input,16);
                if ("ERR".equals(reply) && slip) return false;
                if ("DENIED".equals(reply) || "ERR".equals(reply)) { post(id,State.REJECTED,null); return true; }
                if (!"OK".equals(reply)) throw new IOException("Unknown live response");
                if (!post(id,State.CONNECTED,null)) return true;
                for (;;) {
                    Frame next=new Frame(new JSONArray(line(input,256)));
                    if (!post(id,State.CONNECTED,next)) return true;
                }
            }
        }
    }

    private synchronized boolean post(int id,State state,Frame frame) {
        if (id!=connection) return false;
        snapshot=new Snapshot(state,frame);
        return true;
    }

    private static String line(InputStream input,int max) throws IOException {
        StringBuilder message=new StringBuilder();
        while (message.length()<max) {
            int next=input.read();
            if (next=='\n') return message.toString();
            if (next<32 || next>126) throw new IOException("Invalid live stream");
            message.append((char)next);
        }
        throw new IOException("Live packet too long");
    }

    private static InetSocketAddress endpoint(String source) {
        String[] address=source.trim().split(":",-1);
        if (address.length>2 || !address[0].matches("[0-9]{1,3}(\\.[0-9]{1,3}){3}") ||
                address.length==2 && !address[1].matches("[0-9]{1,5}"))
            throw new IllegalArgumentException("IPv4 address");
        int port=address.length==2 ? Integer.parseInt(address[1]) : DEFAULT_PORT;
        if (port<1 || port>65535) throw new IllegalArgumentException("port");
        String[] octets=address[0].split("\\.");
        byte[] bytes=new byte[4];
        for (int i=0;i<4;i++) {
            int number=Integer.parseInt(octets[i]);
            if (number>255) throw new IllegalArgumentException("IPv4 address");
            bytes[i]=(byte)number;
        }
        try {
            InetAddress ip=InetAddress.getByAddress(bytes);
            if (ip.isAnyLocalAddress() || ip.isMulticastAddress()) throw new IllegalArgumentException("IPv4 address");
            return new InetSocketAddress(ip,port);
        } catch (IOException invalid) { throw new IllegalArgumentException("IPv4 address",invalid); }
    }
}
