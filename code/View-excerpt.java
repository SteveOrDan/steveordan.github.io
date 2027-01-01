// What the server can ask any interface to show. TUIView and GUIView both implement it
public interface View {
    void showMatches(Map<Integer, List<String>> matches);
    void createMatch(int matchID, String hostNickname);
    void selectMatch(int matchID, List<String> nicknames);
    void chooseNickname(String nickname);
    // ... and so on, up to the end of the match
}
