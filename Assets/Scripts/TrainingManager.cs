using UnityEngine;

public class TrainingManager : MonoBehaviour
{
    [Header("차량")]
    public Rigidbody car;

    [Header("학습 구간 시작 위치")]
    public Transform[] startZones;

    [Header("현재 학습 구간")]
    public int currentSection = 0;

    [Header("시작 위치 미세 조정")]
    [Tooltip("차량이 도로에 묻히는 것을 방지하기 위해 시작점보다 조금 위에서 생성")]
    public float spawnHeightOffset = 0.3f;

    [Header("차량 방향")]
    [Tooltip("체크하면 StartZone의 X/Y/Z 회전을 모두 사용합니다. 평평한 도로라면 체크 해제 권장")]
    public bool useFullStartRotation = false;

    [Header("장애물 생성기 - 없으면 비워두어도 됨")]
    public ObstacleSpawner obstacleSpawner;

    private bool resetting = false;

    void Start()
    {
        ResetCurrentSection();
    }

    // 현재 선택된 구간의 StartZone으로 차량 복귀
    public void ResetCurrentSection()
    {
        if (resetting)
            return;

        resetting = true;

        // StartZone 배열 확인
        if (startZones == null || startZones.Length == 0)
        {
            Debug.LogError("Start Zones가 설정되어 있지 않습니다.");
            resetting = false;
            return;
        }

        // currentSection 범위 제한
        currentSection = Mathf.Clamp(
            currentSection,
            0,
            startZones.Length - 1
        );

        Transform startPoint = startZones[currentSection];

        if (startPoint == null)
        {
            Debug.LogError(
                "Section " + currentSection +
                "의 StartZone이 비어 있습니다."
            );

            resetting = false;
            return;
        }

        // 차량 속도 완전히 초기화
        car.linearVelocity = Vector3.zero;
        car.angularVelocity = Vector3.zero;

        // StartZone보다 약간 위쪽에 차량 배치
        Vector3 resetPosition =
            startPoint.position +
            Vector3.up * spawnHeightOffset;

        car.position = resetPosition;

        // 차량 방향 설정
        if (useFullStartRotation)
        {
            // StartZone의 모든 회전값 사용
            car.rotation = startPoint.rotation;
        }
        else
        {
            // 평평한 도로에서는 Y축 방향만 사용
            car.rotation = Quaternion.Euler(
                0f,
                startPoint.eulerAngles.y,
                0f
            );
        }

        // Transform / Rigidbody 상태 즉시 동기화
        Physics.SyncTransforms();

        // 장애물이 있다면 새로 랜덤 생성
        if (obstacleSpawner != null)
        {
            obstacleSpawner.SpawnObstacles();
        }

        Debug.Log(
            "Section " + currentSection +
            " 재시작 / StartZone: " +
            startPoint.name
        );

        resetting = false;
    }

    // 원하는 구간으로 변경
    public void SetSection(int section)
    {
        if (section < 0 || section >= startZones.Length)
        {
            Debug.LogWarning(
                "존재하지 않는 Section 번호입니다: "
                + section
            );

            return;
        }

        currentSection = section;

        ResetCurrentSection();
    }

    // 다음 구간
    public void NextSection()
    {
        if (currentSection < startZones.Length - 1)
        {
            currentSection++;
            ResetCurrentSection();
        }
    }

    // 이전 구간
    public void PreviousSection()
    {
        if (currentSection > 0)
        {
            currentSection--;
            ResetCurrentSection();
        }
    }
}