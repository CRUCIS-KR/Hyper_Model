using UnityEngine;

public class TrainingManager : MonoBehaviour
{
    [Header("차량")]
    public Rigidbody car;

    [Header("학습 구간 시작 위치")]
    public Transform[] startZones;

    [Header("현재 학습 구간")]
    public int currentSection = 0;

    [Header("장애물 생성기")]
    public ObstacleSpawner obstacleSpawner;

    void Start()
    {
        ResetEpisode();
    }

    public void ResetEpisode()
    {
        // 혹시 currentSection 값이 범위를 벗어나면 보정
        currentSection = Mathf.Clamp(
            currentSection,
            0,
            startZones.Length - 1
        );

        Transform startPoint = startZones[currentSection];

        // 차량 속도 초기화
        car.linearVelocity = Vector3.zero;
        car.angularVelocity = Vector3.zero;

        // 현재 구간의 StartZone으로 차량 이동
        car.position = startPoint.position;
        car.rotation = startPoint.rotation;

        // 장애물 다시 생성
        if (obstacleSpawner != null)
        {
            obstacleSpawner.SpawnObstacles();
        }

        Debug.Log(
            "현재 학습 구간: "
            + currentSection
        );
    }

    public void NextSection()
    {
        if (currentSection < startZones.Length - 1)
        {
            currentSection++;

            ResetEpisode();
        }
        else
        {
            Debug.Log("마지막 학습 구간입니다.");
        }
    }

    public void PreviousSection()
    {
        if (currentSection > 0)
        {
            currentSection--;

            ResetEpisode();
        }
    }

    public void SetSection(int section)
    {
        if (section >= 0 &&
            section < startZones.Length)
        {
            currentSection = section;

            ResetEpisode();
        }
    }
}